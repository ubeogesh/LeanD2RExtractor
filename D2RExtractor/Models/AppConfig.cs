using System.Text.Json.Serialization;

namespace D2RExtractor.Models;

/// <summary>
/// The whole configuration: one INI file, <c>LeanD2RExtractor.ini</c>, next to the executable.
/// Relative paths are resolved against the executable's folder, which is the game folder.
/// </summary>
public sealed class AppConfig
{
    public const string FileName = "LeanD2RExtractor.ini";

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
    /// Replace a file in a destination that does not match the store's (an edited file, or a link to
    /// somewhere else) with a link. Off by default: such a file is normally a mod's, and is left alone.
    /// </summary>
    public bool OverwriteMismatching { get; set; }

    /// <summary>
    /// How many destinations are linked at the same time. 1 is one after another. Destinations never
    /// overlap: <see cref="Services.LinkSync.ValidateLayout"/> refuses that.
    /// </summary>
    public int LinkSyncThreads { get; set; } = 1;

    /// <summary>How much goes in the log: errors only, or also what the run did.</summary>
    public LogLevel LogLevel { get; set; } = LogLevel.Error;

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

    /// <summary>
    /// The default config, which is the <c>LeanD2RExtractor.ini</c> shipped beside the exe, embedded so
    /// the app can write it out when the user has not got one. One file, so the two cannot drift.
    /// </summary>
    public static string Template
    {
        get
        {
            using Stream stream = typeof(AppConfig).Assembly.GetManifestResourceStream(FileName)
                                  ?? throw new InvalidOperationException("The default settings file is not embedded.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }

    /// <summary>
    /// Reads the INI-style settings: <c>key = value</c> lines, <c>#</c> or <c>;</c> comments, values
    /// taken literally (so Windows paths need no escaping). <c>Destination</c> and
    /// <c>Install specific</c> may repeat; a key that is absent keeps its default. Throws
    /// <see cref="FormatException"/> naming the line when something cannot be understood.
    /// </summary>
    public static AppConfig Parse(string text)
    {
        var config = new AppConfig();
        var destinations = new List<string>();
        var installSpecific = new List<string>();
        bool sawDestination = false, sawInstallSpecific = false;

        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line[0] is '#' or ';')
                continue;

            int eq = line.IndexOf('=');
            if (eq <= 0)
                throw new FormatException($"line {i + 1}: expected \"key = value\", got \"{line}\".");

            string key = line[..eq].Trim();
            string value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
                value = value[1..^1]; // tolerate quotes someone added out of habit

            switch (NormalizeKey(key))
            {
                case "store": config.Store = value; break;
                case "language": config.Language = value.Length == 0 ? null : value; break;
                case "destination": sawDestination = true; if (value.Length > 0) destinations.Add(value); break;
                case "verifycontents": config.VerifyContents = ParseBool(key, value, i + 1); break;
                case "readonlystore": config.ReadOnlyStore = ParseBool(key, value, i + 1); break;
                case "overwritemismatchingfiles": config.OverwriteMismatching = ParseBool(key, value, i + 1); break;
                case "linksyncthreads": config.LinkSyncThreads = ParseInt(key, value, i + 1); break;
                case "loglevel": config.LogLevel = ParseLogLevel(key, value, i + 1); break;
                case "installspecific": sawInstallSpecific = true; if (value.Length > 0) installSpecific.Add(value); break;
                default: throw new FormatException($"line {i + 1}: unknown setting \"{key}\".");
            }
        }

        if (sawDestination) config.Destinations = destinations;
        if (sawInstallSpecific) config.InstallSpecific = installSpecific;
        return config;
    }

    /// <summary>"Verify contents", "verify-contents" and "verifyContents" are the same key.</summary>
    private static string NormalizeKey(string key) =>
        new string([.. key.Where(c => c is not (' ' or '-' or '_' or '	'))]).ToLowerInvariant();

    private static LogLevel ParseLogLevel(string key, string value, int line) => value.ToLowerInvariant() switch
    {
        "error" or "" => LogLevel.Error,
        "info" => LogLevel.Info,
        _ => throw new FormatException($"line {line}: \"{key}\" must be error or info, got \"{value}\"."),
    };

    private static int ParseInt(string key, string value, int line) =>
        value.Length == 0 ? 1
        : int.TryParse(value, out int n) ? n
        : throw new FormatException($"line {line}: \"{key}\" must be a whole number, got \"{value}\".");

    private static bool ParseBool(string key, string value, int line) => value.ToLowerInvariant() switch
    {
        "true" or "yes" or "on" or "1" => true,
        "false" or "no" or "off" or "0" or "" => false,
        _ => throw new FormatException($"line {line}: \"{key}\" must be true or false, got \"{value}\"."),
    };

    /// <summary>Returns a description of what is wrong with the config, or null if it is usable.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Store))
            return "Store must be a folder path.";

        if (Language is not null
            && !KnownLanguages.Contains(Language, StringComparer.OrdinalIgnoreCase))
            return $"Language is \"{Language}\", which is not one of: {string.Join(", ", KnownLanguages)}.";

        if (Destinations.Any(string.IsNullOrWhiteSpace))
            return "Destination must not be empty.";

        if (LinkSyncThreads is < 1 or > 64)
            return $"Link sync threads must be between 1 and 64; got {LinkSyncThreads}.";

        foreach (string p in NormalizedInstallSpecific)
        {
            if (p.Length == 0 || Path.IsPathRooted(p) || p.Split('\\').Contains(".."))
                return $"Install specific must hold paths inside a destination, such as data\\global\\dataversionbuild.txt; got \"{p}\".";
        }

        return null;
    }

    /// <summary>The language code in its canonical casing, or null.</summary>
    public string? CanonicalLanguage =>
        Language is null ? null : KnownLanguages.First(l => l.Equals(Language, StringComparison.OrdinalIgnoreCase));
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true)]
[JsonSerializable(typeof(StoreManifest))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
