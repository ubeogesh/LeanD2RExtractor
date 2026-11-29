using D2RExtractor.Models;
using D2RExtractor.Services;
using Shouldly;
using Xunit;

namespace D2RExtractor.Tests;

/// <summary>
/// Link sync against real folders and real symbolic links. The rule under test is the one that
/// makes it safe to run on a game folder full of mods: only links into the store are ever touched.
/// </summary>
public sealed class LinkSyncTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"d2rx-links-{Guid.NewGuid():N}");
    private readonly string _storeDir;
    private readonly string _dest;
    private readonly StoreFiles _store;

    public LinkSyncTests()
    {
        _storeDir = Path.Combine(_root, "store");
        _dest = Path.Combine(_root, "game");
        Directory.CreateDirectory(_dest);
        _store = new StoreFiles(_storeDir);
    }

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

    private void RequireLinks() =>
        Assert.SkipUnless(LinkSync.CheckSymlinkSupport(_root) is null, "This machine cannot create symbolic links.");

    private void Put(string rel, string content)
    {
        string path = Path.Combine(_storeDir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private void Record(params string[] rels) =>
        _store.WriteAll(rels.Select(r => new ManifestEntry(r, null, 1)));

    private LinkResult Run(string? language = null, bool overwrite = false, Action<string>? log = null) =>
        LinkSync.Run(_store, language, [_dest], null, log, CancellationToken.None, overwrite);

    private string DestFile(string rel) => Path.Combine(_dest, rel);

    [Fact]
    public void DestinationsThatManageTheSameFilesAreRefused()
    {
        string store = Path.Combine(_root, "elsewhere-store");
        string a = Path.Combine(_root, "a"), b = Path.Combine(_root, "b"), inA = Path.Combine(a, "mods");

        LinkSync.ValidateLayout(store, [a, b]).ShouldBeNull();
        // A mod folder beside a game's data\ folder is fine...
        LinkSync.ValidateLayout(store, [a, b, inA]).ShouldBeNull();
        LinkSync.ValidateLayout(store, [Path.Combine(_root, "D2R"), Path.Combine(_root, "D2RMods")]).ShouldBeNull();
        // ...but the same folder twice, or one inside the other's managed folders, is not.
        LinkSync.ValidateLayout(store, [a, a]).ShouldNotBeNull();
        LinkSync.ValidateLayout(store, [a, Path.Combine(a, @"data\global")]).ShouldNotBeNull();
        LinkSync.ValidateLayout(store, [Path.Combine(a, @"data\global\sub"), a]).ShouldNotBeNull();
    }

    [Fact]
    public void SeveralThreadsGiveTheSameResultAsOne()
    {
        RequireLinks();
        Put(@"base\data\global\a.txt", "a");
        Put(@"base\data\hd\b.txt", "b");
        Record(@"base\data\global\a.txt", @"base\data\hd\b.txt");

        string[] dests = [.. Enumerable.Range(0, 4).Select(i => Path.Combine(_root, $"d{i}"))];
        foreach (string d in dests) Directory.CreateDirectory(d);

        LinkResult result = LinkSync.Run(_store, null, dests, null, null, CancellationToken.None, threads: 4);

        result.Created.ShouldBe(8);
        foreach (string d in dests)
            File.ReadAllText(Path.Combine(d, @"data\hd\b.txt")).ShouldBe("b");

        LinkSync.Run(_store, null, dests, null, null, CancellationToken.None, threads: 4).Changed.ShouldBe(0);
    }

    [Fact]
    public void ABaseFileBecomesALinkThatReadsAsTheStoreFile()
    {
        RequireLinks();
        Put(@"base\data\global\a.txt", "hello");
        Record(@"base\data\global\a.txt");

        LinkResult result = Run();

        result.Created.ShouldBe(1);
        File.ReadAllText(DestFile(@"data\global\a.txt")).ShouldBe("hello");
        new FileInfo(DestFile(@"data\global\a.txt")).LinkTarget.ShouldNotBeNull();
    }

    [Fact]
    public void ASecondRunChangesNothing()
    {
        RequireLinks();
        Put(@"base\data\global\a.txt", "x");
        Record(@"base\data\global\a.txt");
        Run();

        LinkResult again = Run();

        again.Changed.ShouldBe(0);
        again.Unchanged.ShouldBe(1);
    }

    [Fact]
    public void ARealFileAlreadyThereIsAModAndIsLeftAlone()
    {
        RequireLinks();
        Put(@"base\data\global\a.txt", "original");
        Record(@"base\data\global\a.txt");
        Directory.CreateDirectory(DestFile(@"data\global"));
        File.WriteAllText(DestFile(@"data\global\a.txt"), "modded");

        LinkResult result = Run();

        result.Overridden.ShouldBe(1);
        result.Created.ShouldBe(0);
        File.ReadAllText(DestFile(@"data\global\a.txt")).ShouldBe("modded");
    }

    [Fact]
    public void ARealFileIdenticalToTheStoreFileIsTurnedBackIntoALink()
    {
        RequireLinks();
        Put(@"base\data\global\a.txt", "original");
        Record(@"base\data\global\a.txt");
        Directory.CreateDirectory(DestFile(@"data\global"));
        File.WriteAllText(DestFile(@"data\global\a.txt"), "original");
        File.SetAttributes(DestFile(@"data\global\a.txt"), FileAttributes.ReadOnly);

        LinkResult result = Run();

        result.Reclaimed.ShouldBe(1);
        result.Overridden.ShouldBe(0);
        new FileInfo(DestFile(@"data\global\a.txt")).LinkTarget.ShouldNotBeNull();
        File.ReadAllText(DestFile(@"data\global\a.txt")).ShouldBe("original");
        Run().Changed.ShouldBe(0);
    }

    [Fact]
    public void ARealFileOfTheSameSizeButDifferentContentIsStillAMod()
    {
        RequireLinks();
        Put(@"base\data\global\a.txt", "original");
        Record(@"base\data\global\a.txt");
        Directory.CreateDirectory(DestFile(@"data\global"));
        File.WriteAllText(DestFile(@"data\global\a.txt"), "0riginal");

        LinkResult result = Run();

        result.Reclaimed.ShouldBe(0);
        result.Overridden.ShouldBe(1);
        File.ReadAllText(DestFile(@"data\global\a.txt")).ShouldBe("0riginal");
    }

    [Fact]
    public void MismatchingFilesAreListedInTheLogOncePerDestination()
    {
        RequireLinks();
        Put(@"base\data\global\a.txt", "original");
        Put(@"base\data\global\b.txt", "original");
        Record(@"base\data\global\a.txt", @"base\data\global\b.txt");
        Directory.CreateDirectory(DestFile(@"data\global"));
        File.WriteAllText(DestFile(@"data\global\a.txt"), "edited");
        File.WriteAllText(DestFile(@"data\global\b.txt"), "edited too");
        var messages = new List<string>();

        Run(log: messages.Add);

        string report = messages.Single(m => m.StartsWith("Mismatching files"));
        report.ShouldContain(@"data\global\a.txt");
        report.ShouldContain(@"data\global\b.txt");
    }

    [Fact]
    public void MismatchingFilesAreReplacedWhenOverwritingIsOn()
    {
        RequireLinks();
        Put(@"base\data\global\a.txt", "original");
        Put(@"base\data\global\b.txt", "original");
        Record(@"base\data\global\a.txt", @"base\data\global\b.txt");
        Directory.CreateDirectory(DestFile(@"data\global"));
        File.WriteAllText(DestFile(@"data\global\a.txt"), "edited");
        string elsewhere = Path.Combine(_root, "other.txt");
        File.WriteAllText(elsewhere, "mine");
        File.CreateSymbolicLink(DestFile(@"data\global\b.txt"), elsewhere);

        LinkResult result = Run(overwrite: true);

        result.Overwritten.ShouldBe(2);
        result.Overridden.ShouldBe(0);
        File.ReadAllText(DestFile(@"data\global\a.txt")).ShouldBe("original");
        File.ReadAllText(DestFile(@"data\global\b.txt")).ShouldBe("original");
        File.ReadAllText(elsewhere).ShouldBe("mine");
        Run(overwrite: true).Changed.ShouldBe(0);
    }

    [Fact]
    public void ALinkToSomewhereElseIsNotOursToReplace()
    {
        RequireLinks();
        Put(@"base\data\global\a.txt", "original");
        Record(@"base\data\global\a.txt");
        string elsewhere = Path.Combine(_root, "other.txt");
        File.WriteAllText(elsewhere, "mine");
        Directory.CreateDirectory(DestFile(@"data\global"));
        File.CreateSymbolicLink(DestFile(@"data\global\a.txt"), elsewhere);

        Run().Overridden.ShouldBe(1);

        File.ReadAllText(DestFile(@"data\global\a.txt")).ShouldBe("mine");
    }

    [Fact]
    public void TheChosenLanguageShowsThroughInPlaceOfTheBaseFile()
    {
        RequireLinks();
        Put(@"base\data\local\lng\s.json", "english");
        Put(@"locale\deDE\data\local\lng\s.json", "deutsch");
        Record(@"base\data\local\lng\s.json", @"locale\deDE\data\local\lng\s.json");

        Run("deDE");

        File.ReadAllText(DestFile(@"data\local\lng\s.json")).ShouldBe("deutsch");
    }

    [Fact]
    public void ChangingLanguageRepointsTheLinkInsteadOfLeavingTheOldOne()
    {
        RequireLinks();
        Put(@"base\data\local\lng\s.json", "english");
        Put(@"locale\deDE\data\local\lng\s.json", "deutsch");
        Record(@"base\data\local\lng\s.json", @"locale\deDE\data\local\lng\s.json");
        Run("deDE");

        LinkResult result = Run(language: null);

        result.Repointed.ShouldBe(1);
        File.ReadAllText(DestFile(@"data\local\lng\s.json")).ShouldBe("english");
    }

    [Fact]
    public void AFileTheGameDroppedHasItsLinkRemovedButAModsFileStays()
    {
        RequireLinks();
        Put(@"base\data\global\gone.txt", "g");
        Put(@"base\data\global\kept.txt", "k");
        Record(@"base\data\global\gone.txt", @"base\data\global\kept.txt");
        Run();
        File.WriteAllText(DestFile(@"data\global\modfile.txt"), "mod");

        Record(@"base\data\global\kept.txt");
        LinkResult result = Run();

        result.Removed.ShouldBe(1);
        File.Exists(DestFile(@"data\global\gone.txt")).ShouldBeFalse();
        File.Exists(DestFile(@"data\global\kept.txt")).ShouldBeTrue();
        File.ReadAllText(DestFile(@"data\global\modfile.txt")).ShouldBe("mod");
    }

    [Fact]
    public void ADestinationInsideTheStoreIsRefused() =>
        LinkSync.ValidateLayout(_storeDir, [Path.Combine(_storeDir, "x")]).ShouldNotBeNull();

    [Fact]
    public void AStoreInsideTheDestinationsDataFolderIsRefused() =>
        LinkSync.ValidateLayout(Path.Combine(_dest, "data", "store"), [_dest]).ShouldNotBeNull();

    [Fact]
    public void AStoreBesideTheDataFolderIsFine() =>
        LinkSync.ValidateLayout(Path.Combine(_dest, "d2r-store"), [_dest]).ShouldBeNull();

    [Fact]
    public void ASiblingFolderWithASharedPrefixIsNotInsideTheStore()
    {
        LinkSync.IsUnder(@"C:\D2RMods", @"C:\D2R").ShouldBeFalse();
        LinkSync.IsUnder(@"C:\D2R\data", @"C:\D2R").ShouldBeTrue();
    }
}
