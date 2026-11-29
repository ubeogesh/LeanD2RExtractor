using System.Diagnostics;
using System.Security.Cryptography;
using D2RExtractor.Models;
using D2RExtractor.Services.Steam;

namespace D2RExtractor.Services;

/// <summary>Which stage a progress report describes. Only <see cref="Writing"/> and <see cref="Removing"/> have a ratio worth showing for bytes.</summary>
public enum SyncPhase
{
    /// <summary>Opening the storage and listing its files.</summary>
    Enumerating,

    /// <summary>Diffing the archives against what is already stored. Writes nothing.</summary>
    Comparing,

    /// <summary>Checksumming stored files against their recorded content keys. Writes nothing.</summary>
    Verifying,

    /// <summary>Writing files into the store.</summary>
    Writing,

    /// <summary>Deleting files the archives no longer contain.</summary>
    Removing,

    /// <summary>Setting or clearing the read-only flag on stored files.</summary>
    Flagging,

    /// <summary>Reading what is already in a destination, before deciding what to link.</summary>
    CheckingLinks,

    /// <summary>Creating, repointing and removing links in the destinations.</summary>
    Linking,
}

public sealed record SyncProgress(
    SyncPhase Phase,
    int FilesProcessed = 0,
    int TotalFiles = 0,
    long BytesProcessed = 0,
    long TotalBytes = 0,
    string CurrentFile = "");

/// <param name="WasFreshExtract">True when the store did not exist yet, so everything was written.</param>
public sealed record SyncResult(
    bool WasFreshExtract, int FilesWritten, long BytesWritten, int FilesRemoved, int FilesUnchanged);

/// <summary>
/// Brings the store in line with the game archives.
///
/// <para>
/// There is one operation, not three. A missing store, an interrupted run, a game patch and a
/// language change are all the same thing: archive entries compared against what the store holds,
/// writing only the differences. The store has two layers — <c>base\</c> and <c>locale\&lt;lang&gt;\</c> —
/// so a locale file never overwrites its English counterpart; both are kept, and which one a
/// destination sees is decided later, when links are made.
/// </para>
/// </summary>
public sealed class Synchronizer
{
    // CascLib reports virtual paths with a namespace prefix: "data:data\global\…".
    private static readonly string[] BasePrefixes =
    [
        @"data:data\global\",
        @"data:data\hd\",
        @"data:data\local\",
    ];

    /// <summary>Locale files live under two sub-prefixes (confirmed with CascDiagnostic).</summary>
    private static string[] LocalePrefixes(string language)
    {
        string lc = language.ToLowerInvariant();
        return [$@"data:locales\audio\{lc}\", $@"data:locales\data\{lc}\"];
    }

    private const int ChunkSize = 1024 * 1024;

    private readonly record struct Planned(StorageEntry Entry, string RelPath);

    private readonly record struct DiskFile(long Size, bool ReadOnly);

    public SyncResult Run(
        string sourcePath,
        StoreFiles store,
        string? language,
        bool verifyContents,
        bool readOnlyStore,
        IProgress<SyncProgress>? progress,
        Action<string>? log,
        CancellationToken ct,
        IReadOnlyCollection<string>? installSpecific = null)
    {
        ct.ThrowIfCancellationRequested();

        StoreManifest? prior = store.Load();
        bool fresh = prior is null;

        log?.Invoke($"Opening storage at: {sourcePath}");
        log?.Invoke($"Store: {store.Root}");

        using IExtractionBackend backend = CreateBackend(sourcePath, log);

        string[] prefixes = language is null
            ? BasePrefixes
            : [.. BasePrefixes, .. LocalePrefixes(language)];

        List<Planned> files = Enumerate(backend, prefixes, language, progress, log, ct);

        // Install-specific files never enter the store. Dropping them here is enough: a copy left
        // from an earlier run is then an orphan, and is removed like any file the archives lost.
        if (installSpecific is { Count: > 0 })
        {
            var excluded = new HashSet<string>(installSpecific.Select(p => @"base\" + p), StringComparer.OrdinalIgnoreCase);
            int dropped = files.RemoveAll(f => excluded.Contains(f.RelPath));
            if (dropped > 0) log?.Invoke($"Keeping {dropped} install-specific file(s) out of the store.");
        }

        // ---- What the store holds now ---------------------------------------
        progress?.Report(new SyncProgress(SyncPhase.Comparing, TotalFiles: files.Count));

        var onDisk = ScanStore(store, log, ct);

        var recorded = new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase);
        if (prior is not null)
        {
            foreach (ManifestEntry entry in store.EnumerateEntries())
                recorded[entry.RelPath] = entry;   // appended records come last, so the newest wins
        }
        else if (File.Exists(store.EntryPath))
        {
            File.Delete(store.EntryPath);          // a list with no header belongs to nothing
        }

        // Keys from a different storage format mean nothing here (Battle.net CKeys cannot be
        // compared with Steam encoding keys), so the comparison drops to size alone.
        bool keysComparable = prior is not null
                              && backend.KeySource != KeySource.None
                              && string.Equals(prior.KeySource, backend.KeySource, StringComparison.Ordinal);

        if (prior is not null && !keysComparable)
            log?.Invoke($"Recorded keys came from '{prior.KeySource}' but this storage supplies " +
                        $"'{backend.KeySource}' — comparing by size for this run.");

        // Keys can only be checked against a file on disk when they hash the decoded content.
        bool verifyPass = verifyContents && KeySource.IsContentMd5(backend.KeySource);
        if (verifyContents && !verifyPass)
            log?.Invoke("Content verification was requested, but this storage supplies keys that cannot be " +
                        "checked against stored files. Continuing without it.");

        // ---- Classify ---------------------------------------------------------
        var toWrite = new List<Planned>();
        var toSeal = new List<string>();
        var finalEntries = new Dictionary<string, ManifestEntry>(files.Count, StringComparer.OrdinalIgnoreCase);
        int unchanged = 0, verified = 0, examined = 0;
        var tick = Stopwatch.StartNew();

        foreach (Planned file in files)
        {
            ct.ThrowIfCancellationRequested();
            examined++;

            bool onDiskHasFile = onDisk.TryGetValue(file.RelPath, out DiskFile disk);
            long diskSize = disk.Size;
            bool recordedHasFile = recorded.TryGetValue(file.RelPath, out ManifestEntry before);
            bool keyKnown = keysComparable && recordedHasFile && before.Key is not null && file.Entry.ContentKey is not null;

            bool needsWrite;
            if (!recordedHasFile || !onDiskHasFile) needsWrite = true;                      // new or missing
            else if (diskSize != (long)file.Entry.FileSize) needsWrite = true;              // truncated or resized
            else if (keyKnown && before.Key != file.Entry.ContentKey) needsWrite = true;   // the archives changed it
            else if (verifyPass && file.Entry.ContentKey is not null)
            {
                // Everything cheap says it is fine. Hashing is what catches a file damaged outside
                // the app without its size changing.
                string? actual = TryHashFile(Path.Combine(store.Root, file.RelPath));
                verified++;
                needsWrite = actual is null || actual != file.Entry.ContentKey;
            }
            else needsWrite = false;                                                         // right size, key matches or unknowable

            if (needsWrite) toWrite.Add(file);
            else
            {
                unchanged++;
                if (disk.ReadOnly != readOnlyStore) toSeal.Add(file.RelPath);   // flag is out of step with the setting
            }

            finalEntries[file.RelPath] = new ManifestEntry(file.RelPath, file.Entry.ContentKey, (long)file.Entry.FileSize);

            if (tick.ElapsedMilliseconds >= 250)
            {
                progress?.Report(new SyncProgress(
                    verifyPass ? SyncPhase.Verifying : SyncPhase.Comparing, examined, files.Count, CurrentFile: file.RelPath));
                tick.Restart();
            }
        }

        var orphans = recorded.Keys.Where(p => !finalEntries.ContainsKey(p)).ToList();

        log?.Invoke($"Comparison complete — {toWrite.Count:N0} to write, {unchanged:N0} unchanged, " +
                    $"{orphans.Count:N0} to remove." + (verified > 0 ? $" ({verified:N0} checksummed.)" : ""));

        // ---- Apply ------------------------------------------------------------
        // Marked incomplete before anything is written: a crash leaves a header saying so, and the
        // next run resumes by diffing instead of trusting a half-written store.
        var manifest = prior ?? new StoreManifest();
        manifest.IsComplete = false;
        manifest.KeySource = backend.KeySource;
        manifest.Language = language;
        store.Save(manifest);

        long bytesWritten = toWrite.Sum(f => (long)f.Entry.FileSize);

        if (toWrite.Count > 0)
        {
            using StoreFiles.EntryWriter entries = store.OpenEntryWriter();
            WriteFiles(backend, toWrite, store.Root, readOnlyStore, entries, progress, log, ct);
        }

        int removed = RemoveOrphans(store.Root, orphans, progress, log, ct);

        if (toSeal.Count > 0)
        {
            log?.Invoke($"{(readOnlyStore ? "Setting" : "Clearing")} the read-only flag on {toSeal.Count:N0} file(s).");
            int flagged = 0;
            var flagTick = Stopwatch.StartNew();

            foreach (string rel in toSeal)
            {
                ct.ThrowIfCancellationRequested();
                TrySetReadOnly(Path.Combine(store.Root, rel), readOnlyStore);
                flagged++;

                if (flagTick.ElapsedMilliseconds >= 250)
                {
                    progress?.Report(new SyncProgress(SyncPhase.Flagging, flagged, toSeal.Count, CurrentFile: rel));
                    flagTick.Restart();
                }
            }
        }

        // Every write has landed; replace the list in one atomic pass.
        manifest.EntryCount = store.WriteAll(finalEntries.Values);
        manifest.TotalBytes = finalEntries.Values.Sum(e => e.Size);
        manifest.UpdatedAtUtc = DateTime.UtcNow;
        manifest.IsComplete = true;
        store.Save(manifest);

        foreach (string layer in new[] { "base", "locale" })
            RemoveEmptyDirectories(Path.Combine(store.Root, layer), log);

        var result = new SyncResult(fresh, toWrite.Count, bytesWritten, removed, unchanged);
        log?.Invoke($"Done — {result.FilesWritten:N0} written ({FormatBytes(bytesWritten)}), " +
                    $"{result.FilesUnchanged:N0} unchanged, {result.FilesRemoved:N0} removed.");
        return result;
    }

    // -----------------------------------------------------------------------
    // Enumeration and path mapping
    // -----------------------------------------------------------------------

    private static List<Planned> Enumerate(
        IExtractionBackend backend,
        string[] prefixes,
        string? language,
        IProgress<SyncProgress>? progress,
        Action<string>? log,
        CancellationToken ct)
    {
        log?.Invoke("Opening file index…");
        progress?.Report(new SyncProgress(SyncPhase.Enumerating));

        Action<string>? onScan = progress is null ? null
            : file => progress.Report(new SyncProgress(SyncPhase.Enumerating, CurrentFile: file));

        Action<long> onIndexed = ms =>
        {
            log?.Invoke($"File index opened in {ms / 1000.0:F1}s — scanning entries…");
            progress?.Report(new SyncProgress(SyncPhase.Enumerating, CurrentFile: "[scanning entries…]"));
        };

        var sw = Stopwatch.StartNew();
        List<StorageEntry> entries = backend.EnumerateMatching(prefixes, ct, onScan, onIndexed, log);
        log?.Invoke($"Entry scan complete in {sw.Elapsed.TotalSeconds:F1}s — {entries.Count:N0} matching files.");

        ct.ThrowIfCancellationRequested();

        if (entries.Count == 0)
            throw new InvalidOperationException(
                "No matching files were found in the game storage. This folder may not be a Diablo II: " +
                "Resurrected install, or its storage format is not recognised.");

        // Base and locale files have different store paths, so nothing collides; this only guards
        // against a storage listing the same path twice.
        var byPath = new Dictionary<string, Planned>(entries.Count, StringComparer.OrdinalIgnoreCase);
        foreach (StorageEntry entry in entries)
        {
            string rel = StoreRelPath(entry.VirtualPath, language);
            byPath[rel] = new Planned(entry, rel);
        }

        return [.. byPath.Values];
    }

    /// <summary>
    /// Maps a storage virtual path to its place in the store:
    /// <c>data:data\global\x</c> → <c>base\data\global\x</c>, and
    /// <c>data:locales\audio\itit\data\hd\y</c> → <c>locale\itIT\data\hd\y</c>.
    /// </summary>
    internal static string StoreRelPath(string virtualPath, string? language)
    {
        int colon = virtualPath.IndexOf(':');
        string path = colon >= 0 ? virtualPath[(colon + 1)..] : virtualPath;

        if (path.StartsWith(@"locales\", StringComparison.OrdinalIgnoreCase))
        {
            // locales\{type}\{lang}\{rest}
            string[] parts = path.Split('\\', 4);
            if (parts.Length == 4)
                return $@"locale\{language ?? parts[2]}\{parts[3]}";
        }

        return @"base\" + path;
    }

    // -----------------------------------------------------------------------
    // Disk work
    // -----------------------------------------------------------------------

    /// <summary>
    /// Relative path → size for everything in the store's two layers. One directory walk rather
    /// than a stat per file: ~150,000 files cost seconds instead of minutes.
    /// </summary>
    private static Dictionary<string, DiskFile> ScanStore(StoreFiles store, Action<string>? log, CancellationToken ct)
    {
        var result = new Dictionary<string, DiskFile>(220_000, StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };

        var sw = Stopwatch.StartNew();
        foreach (string layer in new[] { "base", "locale" })
        {
            string dir = Path.Combine(store.Root, layer);
            if (!Directory.Exists(dir)) continue;

            foreach (FileInfo fi in new DirectoryInfo(dir).EnumerateFiles("*", options))
            {
                ct.ThrowIfCancellationRequested();
                result[Path.GetRelativePath(store.Root, fi.FullName)] = new DiskFile(fi.Length, fi.IsReadOnly);
            }
        }

        log?.Invoke($"Scanned {result.Count:N0} stored file(s) in {sw.Elapsed.TotalSeconds:F1}s.");
        return result;
    }

    private static void WriteFiles(
        IExtractionBackend backend,
        List<Planned> files,
        string root,
        bool readOnlyStore,
        StoreFiles.EntryWriter entries,
        IProgress<SyncProgress>? progress,
        Action<string>? log,
        CancellationToken ct)
    {
        log?.Invoke($"Writing {files.Count:N0} files…");

        long totalBytes = files.Sum(f => (long)f.Entry.FileSize);
        progress?.Report(new SyncProgress(SyncPhase.Writing, 0, files.Count, 0, totalBytes));

        backend.PrepareExtraction(log);
        try
        {
            byte[] buffer = new byte[ChunkSize];
            int processed = 0, skipped = 0;
            long bytes = 0;
            var tick = Stopwatch.StartNew();

            foreach (Planned file in files)
            {
                ct.ThrowIfCancellationRequested();

                string dest = Path.Combine(root, file.RelPath);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

                // Store files are read-only, so a changed one has to be unlocked before it is rewritten.
                if (File.Exists(dest)) File.SetAttributes(dest, FileAttributes.Normal);

                if (backend.ExtractFile(file.Entry.VirtualPath, dest, buffer))
                {
                    TrySetReadOnly(dest, readOnlyStore);
                    entries.Append(new ManifestEntry(file.RelPath, file.Entry.ContentKey, (long)file.Entry.FileSize));
                }
                else
                    skipped++;

                bytes += (long)file.Entry.FileSize;
                processed++;

                if (tick.ElapsedMilliseconds >= 250)
                {
                    progress?.Report(new SyncProgress(SyncPhase.Writing, processed, files.Count, bytes, totalBytes, file.RelPath));
                    tick.Restart();
                }
            }

            progress?.Report(new SyncProgress(SyncPhase.Writing, processed, files.Count, bytes, totalBytes));

            if (skipped > 0)
                log?.Invoke($"{skipped} file(s) skipped — they could not be opened (likely CDN-only files not present locally).");
        }
        finally
        {
            // Get every record of a written file to disk even if the run is cancelled or fails.
            try { entries.Flush(); } catch (IOException) { }
            backend.FinishExtraction();
        }
    }

    private static int RemoveOrphans(
        string root, List<string> orphans, IProgress<SyncProgress>? progress, Action<string>? log, CancellationToken ct)
    {
        int removed = 0, processed = 0;
        var tick = Stopwatch.StartNew();

        foreach (string rel in orphans)
        {
            ct.ThrowIfCancellationRequested();
            processed++;

            string path = Path.Combine(root, rel);
            if (File.Exists(path))
            {
                try { File.SetAttributes(path, FileAttributes.Normal); File.Delete(path); removed++; }
                catch (Exception ex) { LoggingService.Error($"could not remove '{rel}': {ex.Message}"); }
            }

            if (tick.ElapsedMilliseconds >= 250)
            {
                progress?.Report(new SyncProgress(SyncPhase.Removing, processed, orphans.Count, CurrentFile: rel));
                tick.Restart();
            }
        }

        return removed;
    }

    /// <summary>
    /// Sets or clears the read-only flag. Read-only store files make a mod tool that writes through
    /// a link fail loudly instead of quietly rewriting the one real copy every destination shares;
    /// clear, such a write goes through and changes the store.
    /// </summary>
    private static void TrySetReadOnly(string path, bool readOnly)
    {
        try { File.SetAttributes(path, readOnly ? FileAttributes.ReadOnly : FileAttributes.Normal); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void RemoveEmptyDirectories(string path, Action<string>? log)
    {
        if (!Directory.Exists(path)) return;

        foreach (string sub in Directory.GetDirectories(path))
            RemoveEmptyDirectories(sub, log);

        if (Directory.GetFileSystemEntries(path).Length == 0)
        {
            try { Directory.Delete(path); }
            catch (Exception ex) { LoggingService.Error($"could not remove directory '{path}': {ex.Message}"); }
        }
    }

    /// <summary>MD5 of a file as lower-case hex — directly comparable with a CASC content key. Null if unreadable.</summary>
    private static string? TryHashFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024);
            return Convert.ToHexString(MD5.HashData(stream)).ToLowerInvariant();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    // -----------------------------------------------------------------------
    // Backend and pre-flight checks
    // -----------------------------------------------------------------------

    /// <summary>True for the Steam static-container format, which needs no CascLib.</summary>
    public static bool IsSteamLayout(string folder) => SteamStaticStorage.IsSteamStaticStorage(folder);

    internal static IExtractionBackend CreateBackend(string installPath, Action<string>? log)
    {
        if (IsSteamLayout(installPath))
        {
            log?.Invoke("Detected Steam static-container storage — using the native local reader.");
            return new SteamStaticBackend(installPath, log);
        }

        log?.Invoke("Using the CascLib backend (Battle.net / classic CASC).");
        return new CascLibBackend(installPath);
    }

    /// <summary>Null when the folder looks like a D2R install; otherwise what is wrong.</summary>
    public static string? ValidateSource(string folder)
    {
        if (!Directory.Exists(folder)) return "The folder does not exist.";
        if (IsSteamLayout(folder)) return null;
        if (Directory.Exists(Path.Combine(folder, "Data", "indices"))) return null;

        return "This folder does not look like a Diablo II: Resurrected install. Expected a " +
               @"'Data\indices' folder (Battle.net) or a 'data\.build.config' file (Steam). " +
               "Place LeanD2RExtractor.exe in the game's root folder.";
    }

    /// <summary>A warning when the store's drive is short of space, otherwise null.</summary>
    public static string? CheckDiskSpace(string folder, long requiredBytes = 48L * 1024 * 1024 * 1024)
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!);
            if (drive.AvailableFreeSpace < requiredBytes)
                return $"Only {FormatBytes(drive.AvailableFreeSpace)} is free on {drive.Name}; a full unpack needs about {FormatBytes(requiredBytes)}.";
        }
        catch { /* an unreadable drive is not a reason to refuse */ }

        return null;
    }

    public static string FormatBytes(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):F1} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):F1} MB",
        _ => $"{bytes / 1024.0:F1} KB",
    };
}
