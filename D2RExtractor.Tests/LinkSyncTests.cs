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

    private LinkResult Run(string? language = null) =>
        LinkSync.Run(_store, language, [_dest], null, null, CancellationToken.None);

    private string DestFile(string rel) => Path.Combine(_dest, rel);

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
