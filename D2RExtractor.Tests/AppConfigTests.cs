using System.Text.Json;
using D2RExtractor.Models;
using Shouldly;
using Xunit;

namespace D2RExtractor.Tests;

public sealed class AppConfigTests
{
    private static AppConfig Parse(string json) =>
        JsonSerializer.Deserialize(json, AppJsonContext.Default.AppConfig)!;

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
    }

    [Fact]
    public void AnEmptyObjectFallsBackToTheDefaults()
    {
        AppConfig config = Parse("{}");

        config.Validate().ShouldBeNull();
        config.Store.ShouldBe(@".\d2r-store");
        config.Destinations.ShouldBe(["."]);
    }

    [Fact]
    public void CommentsAndTrailingCommasAreAccepted() =>
        Parse("{ // a note\n \"language\": \"deDE\", }").Language.ShouldBe("deDE");

    [Fact]
    public void ALanguageIsMatchedWithoutRegardToCase() =>
        Parse("""{ "language": "itit" }""").CanonicalLanguage.ShouldBe("itIT");

    [Fact]
    public void AnUnknownLanguageIsRejectedByName() =>
        Parse("""{ "language": "xxXX" }""").Validate().ShouldNotBeNull().ShouldContain("xxXX");

    [Fact]
    public void ABlankStoreIsRejected() =>
        Parse("""{ "store": "  " }""").Validate().ShouldNotBeNull();

    [Fact]
    public void TheVersionFileIsInstallSpecificByDefault()
    {
        Parse("{}").NormalizedInstallSpecific.ShouldBe([@"data\global\dataversionbuild.txt"]);
        Parse(AppConfig.Template).NormalizedInstallSpecific.ShouldBe([@"data\global\dataversionbuild.txt"]);
    }

    [Theory]
    [InlineData("""{ "installSpecific": ["../x"] }""")]
    [InlineData("""{ "installSpecific": ["C:\\x"] }""")]
    [InlineData("""{ "installSpecific": [""] }""")]
    public void InstallSpecificPathsMustStayInsideTheDestination(string json) =>
        Parse(json).Validate().ShouldNotBeNull();

    [Fact]
    public void ABlankDestinationIsRejected() =>
        Parse("""{ "destinations": ["."," "] }""").Validate().ShouldNotBeNull();
}
