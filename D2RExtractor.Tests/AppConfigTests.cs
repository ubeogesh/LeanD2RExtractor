using D2RExtractor.Models;
using Shouldly;
using Xunit;

namespace D2RExtractor.Tests;

public sealed class AppConfigTests
{
    private static AppConfig Parse(string ini) => AppConfig.Parse(ini);

    [Fact]
    public void TheShippedTemplateParsesAndIsValidAsWritten()
    {
        AppConfig config = Parse(AppConfig.Template);

        config.Validate().ShouldBeNull();
        config.Store.ShouldBe(@".\d2r-store");
        config.Language.ShouldBeNull();
        config.Destinations.ShouldBe(["."]);
        config.VerifyContents.ShouldBeFalse();
        config.ReadOnlyStore.ShouldBeFalse();
        config.OverwriteMismatching.ShouldBeFalse();
        config.LogLevel.ShouldBe(LogLevel.Error);
        config.LinkSyncThreads.ShouldBe(1);
    }

    [Fact]
    public void LinkSyncThreadsIsReadAndRangeChecked()
    {
        Parse("Link sync threads = 4").LinkSyncThreads.ShouldBe(4);
        Parse("Link sync threads =").LinkSyncThreads.ShouldBe(1);
        Parse("Link sync threads = 0").Validate().ShouldNotBeNull();
        Parse("Link sync threads = 65").Validate().ShouldNotBeNull();
        Should.Throw<FormatException>(() => Parse("Link sync threads = many"));
    }

    [Fact]
    public void LogLevelAndOverwriteMismatchingAreRead()
    {
        AppConfig config = Parse("Log level = INFO\nOverwrite mismatching files = true");
        config.LogLevel.ShouldBe(LogLevel.Info);
        config.OverwriteMismatching.ShouldBeTrue();
        Should.Throw<FormatException>(() => Parse("Log level = chatty"));
    }

    [Fact]
    public void AnEmptyFileFallsBackToTheDefaults()
    {
        AppConfig config = Parse("");

        config.Validate().ShouldBeNull();
        config.Store.ShouldBe(@".\d2r-store");
        config.Destinations.ShouldBe(["."]);
    }

    [Fact]
    public void PathsAreTakenLiterallyWithSingleBackslashes() =>
        Parse(@"store = D:\Games\My Store").Store.ShouldBe(@"D:\Games\My Store");

    [Fact]
    public void CommentsAndBlankLinesAreIgnored() =>
        Parse("# a note\n; another\n\n language = deDE \n").Language.ShouldBe("deDE");

    [Fact]
    public void RepeatedDestinationsAccumulateAndReplaceTheDefault() =>
        Parse("destination = D:\\a\ndestination = E:\\b").Destinations.ShouldBe([@"D:\a", @"E:\b"]);

    [Fact]
    public void AnEmptyInstallSpecificLineClearsTheDefault() =>
        Parse("Install specific =").InstallSpecific.ShouldBeEmpty();

    [Fact]
    public void BooleansAndKeysAreCaseInsensitive()
    {
        AppConfig config = Parse("Verify contents = Yes\nread-only_store = off");
        config.VerifyContents.ShouldBeTrue();
        Parse("verifyContents = yes").VerifyContents.ShouldBeTrue();
        config.ReadOnlyStore.ShouldBeFalse();
    }

    [Theory]
    [InlineData("bogus = 1", "bogus")]
    [InlineData("just words", "line 1")]
    [InlineData("verifyContents = maybe", "maybe")]
    public void UnreadableLinesAreRejectedByName(string ini, string mention) =>
        Should.Throw<FormatException>(() => Parse(ini)).Message.ShouldContain(mention);

    [Fact]
    public void ALanguageIsMatchedWithoutRegardToCase() =>
        Parse("language = itit").CanonicalLanguage.ShouldBe("itIT");

    [Fact]
    public void AnUnknownLanguageIsRejectedByName() =>
        Parse("language = xxXX").Validate().ShouldNotBeNull().ShouldContain("xxXX");

    [Fact]
    public void ABlankStoreIsRejected() =>
        Parse("store =").Validate().ShouldNotBeNull();

    [Fact]
    public void TheVersionFileIsInstallSpecificByDefault()
    {
        Parse("").NormalizedInstallSpecific.ShouldBe([@"data\global\dataversionbuild.txt"]);
        Parse(AppConfig.Template).NormalizedInstallSpecific.ShouldBe([@"data\global\dataversionbuild.txt"]);
    }

    [Theory]
    [InlineData("Install specific = ../x")]
    [InlineData(@"Install specific = C:\x")]
    public void InstallSpecificPathsMustStayInsideTheDestination(string ini) =>
        Parse(ini).Validate().ShouldNotBeNull();
}
