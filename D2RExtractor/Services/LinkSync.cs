using System.Diagnostics;
using D2RExtractor.Models;

namespace D2RExtractor.Services;

/// <param name="Created">Links newly made.</param>
/// <param name="Repointed">Links of ours that pointed at the wrong store file (a language change, say) and were fixed.</param>
/// <param name="Removed">Links of ours whose file the game no longer has.</param>
/// <param name="Unchanged">Links already correct.</param>
/// <param name="Overridden">Paths holding something that is not our link — a mod's file — and so left alone.</param>
/// <param name="Overwritten">Mismatching files replaced with links because the settings asked for it.</param>
/// <param name="Reclaimed">Real files that were byte-identical to the store's file (a mod tool restoring the original on uninstall, say) and were turned back into links.</param>
public sealed record LinkResult(int Created, int Repointed, int Removed, int Unchanged, int Overridden, int Reclaimed = 0, int Overwritten = 0)
{
    public static LinkResult operator +(LinkResult a, LinkResult b) => new(
        a.Created + b.Created, a.Repointed + b.Repointed, a.Removed + b.Removed,
        a.Unchanged + b.Unchanged, a.Overridden + b.Overridden, a.Reclaimed + b.Reclaimed, a.Overwritten + b.Overwritten);

    public int Changed => Created + Repointed + Removed + Reclaimed + Overwritten;
}

/// <summary>
/// Makes each destination see the store, by one symbolic link per file.
///
/// <para>
/// The rule that makes this safe to run on a folder full of mods: the only thing it ever deletes or
/// replaces is a link whose target is inside the store. A real file, or a link to anywhere else, is
/// somebody's own and is left exactly as it is — which is also how a mod overrides a game file: by
/// putting its own file where the link would be.
/// </para>
/// <para>
/// One exception, which is not a deletion of anyone's work: a real file whose content is identical
/// to the store's file is the original, not a mod. Mod tools produce these when they uninstall (they
/// write the original back as a plain file), so such a file is replaced by the link it should be.
/// </para>
/// <para>
/// Links are per file, never per folder. A folder link would make every mod write land inside the
/// store, and a single file could no longer be replaced independently.
/// </para>
/// </summary>
public static class LinkSync
{
    /// <summary>The parts of <c>data\</c> the store provides; nothing else in a destination is looked at.</summary>
    private static readonly string[] Roots = [@"data\global", @"data\hd", @"data\local"];

    /// <summary>Null when links can be made; otherwise what to tell the person.</summary>
    public static string? CheckSymlinkSupport(string scratchDir)
    {
        string target = Path.Combine(scratchDir, $".probe-{Guid.NewGuid():N}");
        string link = target + ".lnk";

        try
        {
            Directory.CreateDirectory(scratchDir);
            File.WriteAllText(target, "");
            File.CreateSymbolicLink(link, target);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "Windows is not letting this app create symbolic links. Turn on Developer Mode " +
                   "(Settings → Privacy & security → For developers), or run the app as administrator.\n\n" +
                   ex.Message;
        }
        finally
        {
            try { File.Delete(link); } catch { }
            try { File.Delete(target); } catch { }
        }
    }

    /// <summary>Null when the store and destinations can coexist; otherwise what is wrong.</summary>
    public static string? ValidateLayout(string storeRoot, IEnumerable<string> destinations)
    {
        foreach (string dest in destinations)
        {
            if (SamePath(dest, storeRoot) || IsUnder(dest, storeRoot))
                return $"The destination \"{dest}\" is inside the store. Links cannot be made into the folder they point at.";

            if (SamePath(storeRoot, Path.Combine(dest, "data")) || IsUnder(storeRoot, Path.Combine(dest, "data")))
                return $"The store \"{storeRoot}\" is inside the destination's data folder, which the links occupy. Move the store elsewhere.";
        }

        return null;
    }

    public static LinkResult Run(
        StoreFiles store,
        string? language,
        IReadOnlyList<string> destinations,
        IProgress<SyncProgress>? progress,
        Action<string>? log,
        CancellationToken ct,
        bool overwriteMismatching = false)
    {
        Dictionary<string, string> desired = BuildDesired(store, language);
        log?.Invoke($"Linking {desired.Count:N0} files into {destinations.Count} destination(s).");

        var total = new LinkResult(0, 0, 0, 0, 0);
        int done = 0, grand = desired.Count * destinations.Count;

        foreach (string dest in destinations)
        {
            ct.ThrowIfCancellationRequested();
            log?.Invoke($"Destination: {dest}");

            var one = SyncDestination(store.Root, dest, desired, overwriteMismatching, grand, ref done, progress, log, ct);
            log?.Invoke($"  {one.Created:N0} created, {one.Repointed:N0} repointed, {one.Removed:N0} removed, " +
                        $"{one.Unchanged:N0} unchanged, {one.Reclaimed:N0} vanilla replaced, " +
                        $"{one.Overwritten:N0} mismatching overwritten, {one.Overridden:N0} mismatching untouched.");
            total += one;
        }

        return total;
    }

    /// <summary>
    /// Destination-relative path → the store file that should appear there. Base files first, then
    /// the chosen language's locale files on top: that is the layering, and the only place it lives.
    /// </summary>
    private static Dictionary<string, string> BuildDesired(StoreFiles store, string? language)
    {
        var desired = new Dictionary<string, string>(200_000, StringComparer.OrdinalIgnoreCase);
        string localePrefix = language is null ? "" : $@"locale\{language}\";

        foreach (ManifestEntry entry in store.EnumerateEntries())
        {
            if (entry.RelPath.StartsWith(@"base\", StringComparison.OrdinalIgnoreCase))
                desired.TryAdd(entry.RelPath[5..], Path.Combine(store.Root, entry.RelPath));
            else if (language is not null && entry.RelPath.StartsWith(localePrefix, StringComparison.OrdinalIgnoreCase))
                desired[entry.RelPath[localePrefix.Length..]] = Path.Combine(store.Root, entry.RelPath);
        }

        return desired;
    }

    private readonly record struct Existing(string? LinkTarget);

    private static LinkResult SyncDestination(
        string storeRoot,
        string dest,
        Dictionary<string, string> desired,
        bool overwriteMismatching,
        int grandTotal,
        ref int done,
        IProgress<SyncProgress>? progress,
        Action<string>? log,
        CancellationToken ct)
    {
        Dictionary<string, Existing> existing = Scan(dest, desired.Count, progress, ct);

        int created = 0, repointed = 0, removed = 0, unchanged = 0, overridden = 0, reclaimed = 0, overwritten = 0;
        List<string> overwrittenFiles = [], untouchedFiles = [];
        var tick = Stopwatch.StartNew();

        foreach ((string rel, string storeFile) in desired)
        {
            ct.ThrowIfCancellationRequested();
            string path = Path.Combine(dest, rel);

            if (!existing.TryGetValue(rel, out Existing found))
            {
                MakeLink(path, storeFile);
                created++;
            }
            else if (found.LinkTarget is null || !IsUnder(Resolve(found.LinkTarget, path), storeRoot))
            {
                bool isRealFile = found.LinkTarget is null;

                if (isRealFile && TryReclaim(path, storeFile))
                {
                    reclaimed++;
                }
                else if (overwriteMismatching && TryReplaceWithLink(path, storeFile, clearReadOnly: isRealFile))
                {
                    overwritten++;
                    overwrittenFiles.Add(rel);
                }
                else
                {
                    // A real file, or a link to somewhere that is not our store: someone else's, and it wins.
                    overridden++;
                    untouchedFiles.Add(rel);
                }
            }
            else if (SamePath(Resolve(found.LinkTarget, path), storeFile))
            {
                unchanged++;
            }
            else
            {
                File.Delete(path);
                MakeLink(path, storeFile);
                repointed++;
            }

            done++;
            if (tick.ElapsedMilliseconds >= 250)
            {
                progress?.Report(new SyncProgress(SyncPhase.Linking, done, grandTotal, CurrentFile: rel));
                tick.Restart();
            }
        }

        // Links of ours that the store no longer wants there.
        foreach ((string rel, Existing found) in existing)
        {
            if (found.LinkTarget is null || desired.ContainsKey(rel)) continue;

            string path = Path.Combine(dest, rel);
            if (!IsUnder(Resolve(found.LinkTarget, path), storeRoot)) continue;

            File.Delete(path);
            removed++;
        }

        if (removed > 0)
            foreach (string root in Roots)
                RemoveEmptyDirectories(Path.Combine(dest, root));

        LogFiles(log, $"Mismatching files overwritten with links in {dest}", overwrittenFiles);
        LogFiles(log, $"Mismatching files left untouched in {dest}", untouchedFiles);

        progress?.Report(new SyncProgress(SyncPhase.Linking, done, grandTotal));
        return new LinkResult(created, repointed, removed, unchanged, overridden, reclaimed, overwritten);
    }

    /// <summary>
    /// Everything currently under the destination's managed folders, with where each link points.
    /// One walk, rather than a lookup per file: 150,000 files are seconds that way.
    /// </summary>
    private static Dictionary<string, Existing> Scan(
        string dest, int expected, IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        var tick = Stopwatch.StartNew();
        var result = new Dictionary<string, Existing>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };

        foreach (string root in Roots)
        {
            string dir = Path.Combine(dest, root);
            if (!Directory.Exists(dir)) continue;

            foreach (FileInfo fi in new DirectoryInfo(dir).EnumerateFiles("*", options))
            {
                ct.ThrowIfCancellationRequested();

                // Only a reparse point can be a link, and asking a plain file for its link target
                // costs a handle open each — 150,000 of them for nothing.
                string? target = (fi.Attributes & FileAttributes.ReparsePoint) != 0 ? fi.LinkTarget : null;
                result[Path.GetRelativePath(dest, fi.FullName)] = new Existing(target);

                // The total is a guess — what the store would put here — but a bar that moves is
                // better than one that sits still while 150,000 links are opened.
                if (tick.ElapsedMilliseconds >= 250)
                {
                    progress?.Report(new SyncProgress(
                        SyncPhase.CheckingLinks, Math.Min(result.Count, expected), expected, CurrentFile: fi.Name));
                    tick.Restart();
                }
            }
        }

        return result;
    }

    /// <summary>One log message listing the files, or nothing when there are none.</summary>
    private static void LogFiles(Action<string>? log, string heading, List<string> files)
    {
        if (files.Count > 0)
            log?.Invoke($"{heading} ({files.Count:N0}):\n" + string.Join("\n", files.Select(f => "  " + f)));
    }

    /// <summary>
    /// Replaces a real file with a link when it is exactly the store's file. Length is compared first,
    /// so a modded file is almost always dismissed without being read. False (file untouched) when the
    /// content differs or anything about the file cannot be read or replaced, e.g. the game has it open.
    /// </summary>
    private static bool TryReclaim(string path, string storeFile)
    {
        try
        {
            if (new FileInfo(path).Length != new FileInfo(storeFile).Length) return false;
            if (!SameContent(path, storeFile)) return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return TryReplaceWithLink(path, storeFile, clearReadOnly: true);
    }

    /// <summary>
    /// Deletes whatever is at <paramref name="path"/> (a real file, or a link, in which case only the
    /// link goes) and puts a link to the store file there. False, leaving things as they were where
    /// possible, when the delete or the link fails. <paramref name="clearReadOnly"/> is for real files:
    /// the read-only attribute would block the delete.
    /// </summary>
    private static bool TryReplaceWithLink(string path, string storeFile, bool clearReadOnly)
    {
        try
        {
            if (clearReadOnly) File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            MakeLink(path, storeFile);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool SameContent(string a, string b)
    {
        // Under the large-object threshold (85 KB), so a hundred of these do not each allocate on the LOH.
        const int BufferSize = 64 * 1024;
        using var fa = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize);
        using var fb = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize);
        var bufA = new byte[BufferSize];
        var bufB = new byte[BufferSize];

        while (true)
        {
            int n = fa.ReadAtLeast(bufA, bufA.Length, throwOnEndOfStream: false);
            int m = fb.ReadAtLeast(bufB, bufB.Length, throwOnEndOfStream: false);
            if (n != m || !bufA.AsSpan(0, n).SequenceEqual(bufB.AsSpan(0, m))) return false;
            if (n == 0) return true;
        }
    }

    private static void MakeLink(string path, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.CreateSymbolicLink(path, target);
    }

    private static string Resolve(string linkTarget, string linkPath) =>
        Path.GetFullPath(linkTarget, Path.GetDirectoryName(linkPath)!);

    internal static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
                      Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
                      StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="path"/> is inside <paramref name="parent"/>. The separator matters: C:\D2RMods is not inside C:\D2R.</summary>
    internal static bool IsUnder(string path, string parent) =>
        Path.GetFullPath(path).StartsWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static void RemoveEmptyDirectories(string path)
    {
        if (!Directory.Exists(path)) return;

        foreach (string sub in Directory.GetDirectories(path))
            RemoveEmptyDirectories(sub);

        if (Directory.GetFileSystemEntries(path).Length == 0)
        {
            try { Directory.Delete(path); } catch (IOException) { }
        }
    }
}
