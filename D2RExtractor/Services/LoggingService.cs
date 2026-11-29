using D2RExtractor.Models;

namespace D2RExtractor.Services;

/// <summary>
/// Writes <c>LeanD2RExtractor.log</c> next to the executable, cleared on each launch so only the most
/// recent run is kept. Every method swallows IO errors: logging must never be the thing that fails.
/// </summary>
/// <remarks>
/// Two levels. <see cref="Error"/> always lands in the file; <see cref="Write"/> is the running
/// commentary and only lands when <see cref="Level"/> is <see cref="LogLevel.Info"/>.
/// </remarks>
public static class LoggingService
{
    /// <summary>What is kept. Set from the settings file once it has been read.</summary>
    public static LogLevel Level { get; set; } = LogLevel.Error;

    public static readonly string LogPath = Path.Combine(AppContext.BaseDirectory, "LeanD2RExtractor.log");

    /// <summary>Discards the previous run's log. Nothing is written, so a run with no errors leaves no file.</summary>
    public static void Initialize()
    {
        try { File.Delete(LogPath); }
        catch { }
    }

    /// <summary>Informational message; kept only at <see cref="LogLevel.Info"/>.</summary>
    public static void Write(string message)
    {
        if (Level >= LogLevel.Info) Append(message);
    }

    /// <summary>Something went wrong. Always kept.</summary>
    public static void Error(string message) => Append("ERROR: " + message);

    private static readonly object Gate = new();

    private static void Append(string message)
    {
        lock (Gate)
        {
            try { File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss}] {message}\n"); }
            catch { }
        }
    }
}
