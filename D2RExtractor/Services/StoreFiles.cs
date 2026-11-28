using System.Text;
using System.Text.Json;
using D2RExtractor.Models;

namespace D2RExtractor.Services;

/// <summary>
/// The files the store keeps about itself: a small JSON header and a text list of every stored
/// file. Both are written atomically (temp file, then move) so a crash leaves the old one or the
/// new one, never half of either.
/// </summary>
public sealed class StoreFiles(string root)
{
    private const string HeaderName = ".manifest.json";

    public string Root { get; } = root;
    public string HeaderPath => Path.Combine(Root, HeaderName);
    public string EntryPath => Path.Combine(Root, StoreManifest.EntryFileName);

    /// <summary>Everything in the store root that is bookkeeping rather than game content.</summary>
    public IEnumerable<string> BookkeepingPaths => [HeaderPath, EntryPath];

    /// <summary>The header, or null when there is none or it cannot be read.</summary>
    public StoreManifest? Load()
    {
        if (!File.Exists(HeaderPath)) return null;

        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(HeaderPath), AppJsonContext.Default.StoreManifest);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    public void Save(StoreManifest manifest)
    {
        Directory.CreateDirectory(Root);
        string tmp = HeaderPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(manifest, AppJsonContext.Default.StoreManifest));
        File.Move(tmp, HeaderPath, overwrite: true);
    }

    // Sidecar format: "<relPath>\t<contentKeyHex>\t<size>\n", UTF-8 without a BOM. Tabs cannot occur
    // in a Windows path, so nothing needs escaping. The key is empty when none was available.

    public IEnumerable<ManifestEntry> EnumerateEntries()
    {
        if (!File.Exists(EntryPath)) yield break;

        foreach (string line in File.ReadLines(EntryPath))
        {
            if (TryParse(line, out ManifestEntry entry))
                yield return entry;
        }
    }

    /// <summary>Parses one record. False for blank lines and for a torn last line, the worst a crash can leave.</summary>
    internal static bool TryParse(string line, out ManifestEntry entry)
    {
        entry = default;
        if (string.IsNullOrEmpty(line)) return false;

        int t1 = line.IndexOf('\t');
        if (t1 <= 0) return false;

        int t2 = line.IndexOf('\t', t1 + 1);
        if (t2 < 0) return false;

        if (!long.TryParse(line[(t2 + 1)..], out long size)) return false;

        string key = line[(t1 + 1)..t2];
        entry = new ManifestEntry(line[..t1], key.Length == 0 ? null : key, size);
        return true;
    }

    private static string Format(in ManifestEntry e) => $"{e.RelPath}\t{e.Key}\t{e.Size}\n";

    private static StreamWriter OpenWriter(string path, bool append) =>
        new(path, append, new UTF8Encoding(false), bufferSize: 64 * 1024);

    /// <summary>Replaces the list wholesale. Returns how many records it now holds.</summary>
    public int WriteAll(IEnumerable<ManifestEntry> entries)
    {
        Directory.CreateDirectory(Root);
        string tmp = EntryPath + ".new";
        int count = 0;

        using (StreamWriter writer = OpenWriter(tmp, append: false))
        {
            foreach (ManifestEntry entry in entries)
            {
                writer.Write(Format(entry));
                count++;
            }
        }

        File.Move(tmp, EntryPath, overwrite: true);
        return count;
    }

    /// <summary>Opens the list for appending, so files are recorded as they are written.</summary>
    public EntryWriter OpenEntryWriter()
    {
        Directory.CreateDirectory(Root);
        return new EntryWriter(OpenWriter(EntryPath, append: true));
    }

    /// <summary>
    /// Appends records as files land. Flushing is time-based, so the cost does not grow with the
    /// file count, and the list is on disk even if the run is cancelled.
    /// </summary>
    public sealed class EntryWriter(StreamWriter writer) : IDisposable
    {
        private readonly System.Diagnostics.Stopwatch _sinceFlush = System.Diagnostics.Stopwatch.StartNew();

        public int Appended { get; private set; }

        public void Append(in ManifestEntry entry)
        {
            writer.Write(Format(entry));
            Appended++;

            if (_sinceFlush.ElapsedMilliseconds >= 5000)
                Flush();
        }

        public void Flush()
        {
            writer.Flush();
            _sinceFlush.Restart();
        }

        public void Dispose() => writer.Dispose();
    }
}
