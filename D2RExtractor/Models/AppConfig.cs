using System.Text.Json;
using System.Text.Json.Serialization;

namespace D2RExtractor.Models;

/// <summary>
/// The whole configuration: one JSON file, <c>LeanD2RExtractor.json</c>, next to the executable.
/// Relative paths are resolved against the executable's folder, which is the game folder.
/// </summary>
public sealed class AppConfig
{
    public const string FileName = "LeanD2RExtractor.json";

    /// <summary>Where the game's files are unpacked to. One real copy, shared by every destination.</summary>
    public string Store { get; set; } = @".\d2r-store";

    /// <summary>
    /// Language code of the locale files to unpack as well (e.g. "itIT"), or null for none. Kept in
    /// the store as its own layer, so changing it never disturbs the base files.
    /// </summary>
    public string? Language { get; set; }

    /// <summary>
    /// Folders that get links to the store's files. "." is the game folder itself. Unused until the
    /// link stage lands; read and validated now so the file format does not change under anyone.
    /// </summary>
    public List<string> Destinations { get; set; } = ["."];

    /// <summary>
    /// Also checksum every stored file against its recorded content key. Reads the whole store
    /// (tens of GB), so off by default; it catches files damaged outside the app.
    /// </summary>
    public bool VerifyContents { get; set; }

    /// <summary>
    /// Mark stored files read-only, so a mod tool writing through a link is refused instead of
    /// silently changing the shared copy. Off while mod tools cannot yet replace a link rather than
    /// write through it; with it off, such a write changes the store.
    /// </summary>
    public bool ReadOnlyStore { get; set; }

    /// <summary>
    /// Files that describe one particular install's build, and so cannot be shared between installs
    /// (Steam and Battle.net ship different <c>dataversionbuild.txt</c>, and the game warns when it
    /// does not match). They are kept out of the store and never linked; instead each destination
    /// that is itself a game install gets a real copy read from its own archive. Paths are relative
    /// to the destination.
    /// </summary>
    public List<string> InstallSpecific { get; set; } = [@"data\global\dataversionbuild.txt"];

    /// <summary><see cref="InstallSpecific"/> with forward slashes and a leading ".\" removed.</summary>
    public IEnumerable<string> NormalizedInstallSpecific =>
        InstallSpecific.Select(p => p.Trim().Replace('/', '\\')).Select(p => p.StartsWith(@".\") ? p[2..] : p);

    /// <summary>Language codes the game ships locale files for.</summary>
    public static readonly string[] KnownLanguages =
        ["deDE", "enUS", "esES", "esMX", "frFR", "itIT", "jaJP", "koKR", "plPL", "ptBR", "ruRU", "zhCN", "zhTW"];

    /// <summary>The config as first written: hand-formatted so it can carry comments.</summary>
    public const string Template = """
        {
          // Where the game's files are unpacked to. Relative paths start from this folder.
          "store": ".\\d2r-store",

          // Locale files to unpack as well, e.g. "itIT" or "deDE". null for none.
          // Known: deDE enUS esES esMX frFR itIT jaJP koKR plPL ptBR ruRU zhCN zhTW
          "language": null,

          // Folders that receive links to the stored files. "." is this folder.
          "destinations": ["."],

          // Also checksum every stored file on each run. Slow (reads tens of GB).
          "verifyContents": false,

          // Make stored files read-only so a mod tool cannot write through a link into the store.
          // Off for now: tools that overwrite files in place (D2RMM direct mode) need it off.
          "readOnlyStore": false,

          // Files that differ between installs (Steam vs Battle.net) and so are not shared. They are
          // not stored or linked; each destination that is a game install gets its own copy, read from
          // its own archive. A destination that is not an install (a mods folder) does not get one:
          // put it there yourself.
          "installSpecific": ["data\\global\\dataversionbuild.txt"]
        }
        """;

    /// <summary>Returns a description of what is wrong with the config, or null if it is usable.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Store))
            return "\"store\" must be a folder path.";

        if (Language is not null
            && !KnownLanguages.Contains(Language, StringComparer.OrdinalIgnoreCase))
            return $"\"language\" is \"{Language}\", which is not one of: {string.Join(", ", KnownLanguages)}.";

        if (Destinations.Any(string.IsNullOrWhiteSpace))
            return "\"destinations\" contains an empty path.";

        foreach (string p in NormalizedInstallSpecific)
        {
            if (p.Length == 0 || Path.IsPathRooted(p) || p.Split('\\').Contains(".."))
                return $"\"installSpecific\" must hold paths inside a destination, such as data\\global\\dataversionbuild.txt; got \"{p}\".";
        }

        return null;
    }

    /// <summary>The language code in its canonical casing, or null.</summary>
    public string? CanonicalLanguage =>
        Language is null ? null : KnownLanguages.First(l => l.Equals(Language, StringComparison.OrdinalIgnoreCase));
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    WriteIndented = true)]
[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(StoreManifest))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
