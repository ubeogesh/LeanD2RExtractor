namespace D2RExtractor.Services;

/// <summary>
/// Writes <c>LeanD2RExtractor.log</c> next to the executable, cleared on each launch so only the most
/// recent run is kept. Every method swallows IO errors: logging must never be the thing that fails.
/// </summary>
public static class LoggingService
{
    public static readonly string LogPath = Path.Combine(AppContext.BaseDirectory, "LeanD2RExtractor.log");

    public static void Initialize()
    {
        try { File.WriteAllText(LogPath, $"[Lean D2R Extractor] Run started {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n"); }
        catch { }
    }

    public static void Write(string message)
    {
        try { File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss}] {message}\n"); }
        catch { }
    }
}
