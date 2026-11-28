using D2RExtractor.Services;
using Shouldly;
using Xunit;

namespace D2RExtractor.Tests;

/// <summary>
/// Where each archive path lands in the store. Base and locale files share a game path, so the
/// layering is the only thing keeping a translated file from overwriting its English original.
/// </summary>
public sealed class StorePathTests
{
    [Theory]
    [InlineData(@"data:data\global\allcofs.bin", @"base\data\global\allcofs.bin")]
    [InlineData(@"data:data\hd\items\rune.dds", @"base\data\hd\items\rune.dds")]
    [InlineData(@"data:data\local\lng\strings\x.json", @"base\data\local\lng\strings\x.json")]
    public void BaseFilesGoInTheBaseLayer(string virtualPath, string expected) =>
        Synchronizer.StoreRelPath(virtualPath, language: null).ShouldBe(expected);

    [Fact]
    public void AudioLocaleFilesGoInTheLanguageLayerWithTheConfiguredCasing()
    {
        Synchronizer.StoreRelPath(@"data:locales\audio\itit\data\hd\local\sfx\x.flac", "itIT")
            .ShouldBe(@"locale\itIT\data\hd\local\sfx\x.flac");
    }

    [Fact]
    public void TextLocaleFilesGoInTheLanguageLayer()
    {
        Synchronizer.StoreRelPath(@"data:locales\data\dede\data\local\lng\y.json", "deDE")
            .ShouldBe(@"locale\deDE\data\local\lng\y.json");
    }

    [Fact]
    public void ALocaleFileAndItsBaseCounterpartDoNotCollide()
    {
        string baseFile = Synchronizer.StoreRelPath(@"data:data\local\lng\y.json", "deDE");
        string localeFile = Synchronizer.StoreRelPath(@"data:locales\data\dede\data\local\lng\y.json", "deDE");

        baseFile.ShouldNotBe(localeFile);
    }
}
