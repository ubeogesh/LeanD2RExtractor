using D2RExtractor.Services;
using Shouldly;
using Xunit;

namespace D2RExtractor.Tests;

/// <summary>Per-install files, against real folders and a stand-in for the game archive.</summary>
public sealed class InstallSpecificFilesTests : IDisposable
{
    private const string Rel = @"data\global\dataversionbuild.txt";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"d2rx-own-{Guid.NewGuid():N}");

    public InstallSpecificFilesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            foreach (string f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, recursive: true);
        }
        catch { }
    }

    private string Folder(string name)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>An archive holding one file, <see cref="Rel"/>, with the given content (or none).</summary>
    private sealed class FakeArchive(string? content) : IExtractionBackend
    {
        public string KeySource => "none";
        public List<D2RExtractor.Models.StorageEntry> EnumerateMatching(string[] p, CancellationToken ct, Action<string>? a, Action<long>? b, Action<string>? c) => [];
        public void PrepareExtraction(Action<string>? log) { }
        public bool ExtractFile(string v, string d, byte[] buffer) => false;
        public void FinishExtraction() { }
        public void Dispose() { }

        public bool ExtractOne(string virtualPath, string destPath, Action<string>? log)
        {
            if (content is null || virtualPath != @"data:" + Rel) return false;
            File.WriteAllText(destPath, content);
            return true;
        }
    }

    private InstallSpecificResult Run(Dictionary<string, string?> archives) =>
        InstallSpecificFiles.Run(
            [.. archives.Keys], [Rel],
            dest => archives[dest] is { } c ? new FakeArchive(c) : (archives.ContainsKey(dest) && IsInstall(dest) ? new FakeArchive(null) : null),
            null, CancellationToken.None);

    // A folder named "install*" stands for a game install, anything else for a mods folder.
    private static bool IsInstall(string dest) => Path.GetFileName(dest).StartsWith("install");

    private static string Read(string dest) => File.ReadAllText(Path.Combine(dest, Rel));

    [Fact]
    public void AnInstallGetsARealCopyFromItsOwnArchive()
    {
        string steam = Folder("install-steam");

        InstallSpecificResult result = Run(new() { [steam] = "95032" });

        result.Written.ShouldBe(1);
        Read(steam).ShouldBe("95032");
        new FileInfo(Path.Combine(steam, Rel)).LinkTarget.ShouldBeNull();
    }

    [Fact]
    public void EachInstallKeepsItsOwnVersion()
    {
        string steam = Folder("install-steam"), bnet = Folder("install-bnet");

        Run(new() { [steam] = "95031", [bnet] = "95032" });

        Read(steam).ShouldBe("95031");
        Read(bnet).ShouldBe("95032");
    }

    [Fact]
    public void ASecondRunChangesNothing()
    {
        string steam = Folder("install-steam");
        Run(new() { [steam] = "95032" });

        InstallSpecificResult again = Run(new() { [steam] = "95032" });

        again.Written.ShouldBe(0);
        again.Unchanged.ShouldBe(1);
    }

    [Fact]
    public void AGamePatchReplacesTheCopy()
    {
        string steam = Folder("install-steam");
        Run(new() { [steam] = "95032" });

        InstallSpecificResult patched = Run(new() { [steam] = "95099" });

        patched.Written.ShouldBe(1);
        Read(steam).ShouldBe("95099");
    }

    [Fact]
    public void ADestinationWithoutAnArchiveIsReportedNotWritten()
    {
        string mods = Folder("mods");

        InstallSpecificResult result = Run(new() { [mods] = null });

        result.Written.ShouldBe(0);
        result.Missing.ShouldBe([(mods, Rel)]);
        File.Exists(Path.Combine(mods, Rel)).ShouldBeFalse();
    }

    [Fact]
    public void ACopyThePersonPutInANonInstallIsKeptAndNotReported()
    {
        string mods = Folder("mods");
        Directory.CreateDirectory(Path.Combine(mods, @"data\global"));
        File.WriteAllText(Path.Combine(mods, Rel), "mine");

        InstallSpecificResult result = Run(new() { [mods] = null });

        result.Missing.ShouldBeEmpty();
        Read(mods).ShouldBe("mine");
    }

    [Fact]
    public void NoTemporaryFileIsLeftBehind()
    {
        string steam = Folder("install-steam");

        Run(new() { [steam] = "95032" });

        Directory.GetFiles(Path.Combine(steam, @"data\global")).Select(Path.GetFileName)
            .ShouldBe(["dataversionbuild.txt"]);
    }
}
