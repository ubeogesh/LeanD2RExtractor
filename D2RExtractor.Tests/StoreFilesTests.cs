using D2RExtractor.Models;
using D2RExtractor.Services;
using Shouldly;
using Xunit;

namespace D2RExtractor.Tests;

/// <summary>
/// The files the store keeps about itself, exercised as real files. The next run decides what to
/// rewrite and what to delete from these, so a parsing slip means re-downloading 45 GB or, worse,
/// trusting a file that is wrong.
/// </summary>
public sealed class StoreFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"d2rx-tests-{Guid.NewGuid():N}");
    private readonly StoreFiles _store;

    public StoreFilesTests()
    {
        Directory.CreateDirectory(_root);
        _store = new StoreFiles(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void AHeaderSurvivesBeingSavedAndReadBack()
    {
        _store.Save(new StoreManifest { IsComplete = true, KeySource = KeySource.CascCKey, Language = "itIT", EntryCount = 7, TotalBytes = 99 });

        StoreManifest? back = _store.Load();

        back.ShouldNotBeNull();
        back.IsComplete.ShouldBeTrue();
        back.KeySource.ShouldBe(KeySource.CascCKey);
        back.Language.ShouldBe("itIT");
        back.EntryCount.ShouldBe(7);
        back.TotalBytes.ShouldBe(99);
    }

    [Fact]
    public void ANewStoreHasNoHeader() => _store.Load().ShouldBeNull();

    [Fact]
    public void ACorruptHeaderReadsAsAbsentRatherThanThrowing()
    {
        File.WriteAllText(_store.HeaderPath, "{ not json");
        _store.Load().ShouldBeNull();
    }

    [Fact]
    public void AppendedEntriesReadBackIntactIncludingAMissingKey()
    {
        using (var writer = _store.OpenEntryWriter())
        {
            writer.Append(new ManifestEntry(@"base\data\global\a.bin", "abc123", 10));
            writer.Append(new ManifestEntry(@"base\data\global\b.bin", null, 20));
        }

        var entries = _store.EnumerateEntries().ToList();

        entries.Count.ShouldBe(2);
        entries[0].ShouldBe(new ManifestEntry(@"base\data\global\a.bin", "abc123", 10));
        entries[1].ShouldBe(new ManifestEntry(@"base\data\global\b.bin", null, 20));
    }

    [Fact]
    public void ATornFinalLineIsSkippedAndEverythingBeforeItSurvives()
    {
        File.WriteAllText(_store.EntryPath, "base/one\tk1\t5\nbase/two\tk2\t6\nbase/thr");

        _store.EnumerateEntries().Select(e => e.RelPath).ShouldBe(["base/one", "base/two"]);
    }

    [Fact]
    public void WritingTheWholeListReplacesWhatWasThereAndCountsIt()
    {
        using (var writer = _store.OpenEntryWriter())
            writer.Append(new ManifestEntry("old", "k", 1));

        int count = _store.WriteAll([new ManifestEntry("new1", "a", 2), new ManifestEntry("new2", null, 3)]);

        count.ShouldBe(2);
        _store.EnumerateEntries().Select(e => e.RelPath).ShouldBe(["new1", "new2"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no tabs at all")]
    [InlineData("path\tkey")]
    [InlineData("path\tkey\tnot-a-number")]
    [InlineData("\tkey\t5")]
    public void MalformedRecordsAreRejected(string line) =>
        StoreFiles.TryParse(line, out _).ShouldBeFalse();
}
