namespace D2RExtractor.Models;

/// <summary>One stored file as recorded in the store's file list.</summary>
/// <param name="RelPath">Path relative to the store root, e.g. <c>base\data\global\allcofs.bin</c>.</param>
/// <param name="Key">Content key the file was unpacked from (see <see cref="KeySource"/>), or null.</param>
/// <param name="Size">Size in bytes when unpacked.</param>
public readonly record struct ManifestEntry(string RelPath, string? Key, long Size);

/// <summary>
/// The store's header record. The per-file list lives beside it in a text sidecar, because a full
/// unpack records ~150,000 files and the header changes far more often than the list does.
/// </summary>
public sealed class StoreManifest
{
    public const string EntryFileName = ".files.txt";

    /// <summary>Written false before the first file lands and true only when a run finishes.</summary>
    public bool IsComplete { get; set; }

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Which <see cref="Models.KeySource"/> the recorded keys came from.</summary>
    public string? KeySource { get; set; }

    /// <summary>The locale layer the store was built with, or null for none.</summary>
    public string? Language { get; set; }

    public int EntryCount { get; set; }

    public long TotalBytes { get; set; }
}
