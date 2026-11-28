namespace D2RExtractor.Services;

/// <param name="Written">Real copies written or replaced because the install's archive differs.</param>
/// <param name="Unchanged">Copies already identical to the archive's.</param>
/// <param name="LeftAlone">Paths holding a link that is not ours; left exactly as found.</param>
/// <param name="Missing">Files a destination has no way to get: it holds no game archive and no copy of its own.</param>
internal sealed record InstallSpecificResult(
    int Written, int Unchanged, int LeftAlone, IReadOnlyList<(string Destination, string RelPath)> Missing)
{
    public static readonly InstallSpecificResult None = new(0, 0, 0, []);
}

/// <summary>
/// Gives each destination its own copy of the files that differ from one install to the next.
///
/// <para>
/// These files are not in the store, so there is nothing to link. A destination that is itself a
/// game install reads the file from its own archive and keeps it as a real file, refreshed on every
/// run so a patch never leaves it stale. A destination that is not an install, such as a mods
/// folder, has no archive to read; it is reported rather than guessed at, and a copy the person
/// has put there is left alone.
/// </para>
/// </summary>
internal static class InstallSpecificFiles
{
    private const string TempSuffix = ".d2rx-tmp";

    /// <param name="openArchive">The archive of a destination, or null when it holds none. Disposed here.</param>
    public static InstallSpecificResult Run(
        IReadOnlyList<string> destinations,
        IReadOnlyCollection<string> relPaths,
        Func<string, IExtractionBackend?> openArchive,
        Action<string>? log,
        CancellationToken ct)
    {
        if (relPaths.Count == 0) return InstallSpecificResult.None;

        int written = 0, unchanged = 0, leftAlone = 0;
        var missing = new List<(string, string)>();

        foreach (string dest in destinations)
        {
            ct.ThrowIfCancellationRequested();

            using IExtractionBackend? archive = openArchive(dest);
            if (archive is null)
            {
                foreach (string rel in relPaths)
                    if (!Exists(Path.Combine(dest, rel)))
                        missing.Add((dest, rel));

                log?.Invoke($"Install-specific files: {dest} holds no game archive, so none were written there.");
                continue;
            }

            foreach (string rel in relPaths)
            {
                ct.ThrowIfCancellationRequested();
                string path = Path.Combine(dest, rel);

                if (IsLink(path))
                {
                    leftAlone++;
                    log?.Invoke($"  left alone (a link, not ours to replace): {path}");
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temp = path + TempSuffix;

                try
                {
                    if (!archive.ExtractOne("data:" + rel, temp, log))
                    {
                        // The archive has no such file (a game version without it): nothing to write.
                        log?.Invoke($"  {rel}: not in {dest}'s archive.");
                        if (!Exists(path)) missing.Add((dest, rel));
                        continue;
                    }

                    if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(temp)))
                    {
                        unchanged++;
                        continue;
                    }

                    if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
                    File.Move(temp, path, overwrite: true);
                    written++;
                    log?.Invoke($"  wrote {path} from its own archive.");
                }
                finally
                {
                    try { File.Delete(temp); } catch (IOException) { }
                }
            }
        }

        return new InstallSpecificResult(written, unchanged, leftAlone, missing);
    }

    /// <summary>Whether something is at the path, a dangling link included.</summary>
    private static bool Exists(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }
}
