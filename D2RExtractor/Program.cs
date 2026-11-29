using D2RExtractor.Models;
using D2RExtractor.Services;
using D2RExtractor.Ui;

namespace D2RExtractor;

internal static class Program
{
    /// <summary>
    /// The run: read the config, look at what is in the store, and do whatever brings it up to date.
    /// There are no modes to pick — a missing store, an interrupted run, a game patch and a language
    /// change all come out of the same comparison.
    /// </summary>
    /// <remarks>
    /// <c>--source &lt;folder&gt;</c> reads from a folder other than the executable's own. It exists
    /// for development; the intended use is the exe sitting in the game folder.
    /// </remarks>
    [STAThread]
    private static int Main(string[] args)
    {
        LoggingService.Initialize();

        try
        {
            return Run(args);
        }
        catch (OperationCanceledException)
        {
            LoggingService.Write("Cancelled.");
            Dialogs.Info("Cancelled. Files already unpacked are kept, and the next run carries on from there.");
            return 2;
        }
        catch (Exception ex)
        {
            LoggingService.Error(ex.ToString());
            Dialogs.Error($"{ex.Message}\n\nDetails are in:\n{LoggingService.LogPath}");
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        string exeDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        string source = Option(args, "--source") ?? exeDir;
        string configPath = Path.Combine(exeDir, AppConfig.FileName);

        // ---- Config -------------------------------------------------------------
        // The settings are meant to be edited before the first run, which unpacks ~45 GB. The release
        // ships the file; if it is missing, write the default and stop so it can be looked at.
        if (!File.Exists(configPath))
        {
            File.WriteAllText(configPath, AppConfig.Template);
            Dialogs.Info($"No settings file was found, so a default one was created:\n{configPath}\n\n" +
                         "Edit it (where to unpack, which language), then run again. Nothing has been unpacked yet.");
            return 2;
        }

        AppConfig config;
        try
        {
            config = AppConfig.Parse(File.ReadAllText(configPath));
        }
        catch (FormatException ex)
        {
            Dialogs.Error($"{AppConfig.FileName} could not be read: {ex.Message}\n\n{configPath}");
            return 1;
        }

        LoggingService.Level = config.LogLevel;
        LoggingService.Write($"Run started {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        if (config.Validate() is { } problem)
        {
            Dialogs.Error($"{AppConfig.FileName}: {problem}\n\n{configPath}");
            return 1;
        }

        // ---- Preconditions --------------------------------------------------------
        if (Synchronizer.ValidateSource(source) is { } bad)
        {
            Dialogs.Error(bad + $"\n\nLooked in:\n{source}");
            return 1;
        }

        string storeRoot = Path.GetFullPath(config.Store, exeDir);
        var store = new StoreFiles(storeRoot);
        string? language = config.CanonicalLanguage;

        // Destinations are resolved the same way as the store: relative to this folder, so "." is the
        // game folder the exe sits in.
        // Each is remembered as written in the settings, which is how messages should name it.
        var written = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string d in config.Destinations)
            written.TryAdd(Path.GetFullPath(d, exeDir), d);
        string[] destinations = [.. written.Keys];

        if (LinkSync.ValidateLayout(storeRoot, destinations) is { } layout)
        {
            Dialogs.Error($"{AppConfig.FileName}: {layout}");
            return 1;
        }

        // Found out now, not after an hour of unpacking.
        if (destinations.Length > 0 && LinkSync.CheckSymlinkSupport(storeRoot) is { } noLinks)
        {
            Dialogs.Error(noLinks);
            return 1;
        }

        LoggingService.Write($"Source: {source}");
        LoggingService.Write($"Store: {storeRoot}; language: {language ?? "none"}; verify: {config.VerifyContents}");

        bool fresh = store.Load() is null;
        if (fresh && Synchronizer.CheckDiskSpace(storeRoot) is { } space
            && !Dialogs.Confirm(space + "\n\nContinue anyway?"))
        {
            return 2;
        }

        // ---- Do it ------------------------------------------------------------------
        string[] installSpecific = [.. config.NormalizedInstallSpecific];

        var sync = new Synchronizer();
        (SyncResult result, LinkResult links, InstallSpecificResult own) = ProgressDialog.Run(
            fresh ? "Unpacking Diablo II: Resurrected" : "Updating the unpacked game files",
            (progress, ct) =>
            {
                SyncResult synced = sync.Run(source, store, language, config.VerifyContents, config.ReadOnlyStore, progress, LoggingService.Write, ct, installSpecific);
                LinkResult linked = LinkSync.Run(store, language, destinations, progress, LoggingService.Write, ct, config.OverwriteMismatching, config.LinkSyncThreads);

                // After linking, which removes any link left from when these files were in the store.
                InstallSpecificResult ownFiles = InstallSpecificFiles.Run(
                    destinations, installSpecific,
                    dest => Synchronizer.ValidateSource(dest) is null ? Synchronizer.CreateBackend(dest, LoggingService.Write) : null,
                    LoggingService.Write, ct);
                return (synced, linked, ownFiles);
            });

        Dialogs.Info(Summarise(result, links, own, written));
        return 0;
    }

    private static string Summarise(SyncResult r, LinkResult l, InstallSpecificResult own, IReadOnlyDictionary<string, string> written)
    {
        string text = r.FilesWritten == 0 && r.FilesRemoved == 0
            ? $"The stored game files are up to date ({r.FilesUnchanged:N0} files checked)."
            : $"{(r.WasFreshExtract ? "Unpacked" : "Updated")} the store: {r.FilesWritten:N0} files written " +
              $"({Synchronizer.FormatBytes(r.BytesWritten)}), {r.FilesRemoved:N0} removed, {r.FilesUnchanged:N0} unchanged.";

        text += l.Changed == 0
            ? $"\n\nLinks are up to date ({l.Unchanged:N0})."
            : $"\n\nLinks: {l.Created:N0} created, {l.Repointed:N0} repointed, {l.Removed:N0} removed, {l.Unchanged:N0} unchanged.";

        if (l.Reclaimed > 0)
            text += $"\n{l.Reclaimed:N0} vanilla file(s) replaced with links.";

        if (l.Overwritten > 0)
            text += $"\n{l.Overwritten:N0} mismatching file(s) overwritten with links.";

        if (l.Overridden > 0)
            text += $"\n{l.Overridden:N0} mismatching file(s) untouched.";

        if (own.Written > 0)
            text += $"\n\n{own.Written:N0} install-specific file(s) written from the install's own archive.";

        foreach (var place in own.Missing.GroupBy(m => m.Destination, StringComparer.OrdinalIgnoreCase))
            text += $"\n\nNot a game installation:\n{written.GetValueOrDefault(place.Key, place.Key)}\nMake sure it has these installation-specific files:\n" +
                    string.Join("\n", place.Select(m => m.RelPath));

        return text;
    }

    private static string? Option(string[] args, string name)
    {
        int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
