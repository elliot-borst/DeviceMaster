using DeviceMaster.Control;

namespace DeviceMaster.Core.Tests;

public class ThemeChoiceTests
{
    [Theory]
    [InlineData(ThemeChoice.Dark, true, true)]
    [InlineData(ThemeChoice.Dark, false, true)]
    [InlineData(ThemeChoice.Light, false, false)]
    [InlineData(ThemeChoice.Light, true, false)]
    [InlineData(ThemeChoice.System, true, false)]
    [InlineData(ThemeChoice.System, false, true)]
    public void UseDark_FollowsTheChoiceOrWindows(ThemeChoice choice, bool windowsLight, bool dark) =>
        Assert.Equal(dark, ThemeChoices.UseDark(choice, windowsLight));

    [Fact]
    public void UseDark_SystemIsDarkWhenWindowsCantBeRead() =>
        Assert.True(ThemeChoices.UseDark(ThemeChoice.System, null));

    [Fact]
    public void Settings_DefaultFollowsWindows() =>
        Assert.Equal(ThemeChoice.System, new ControlSettings().Theme);

    [Fact]
    public void Settings_ThemeRoundTripsByName()
    {
        var json = new ControlSettings { Theme = ThemeChoice.Light }.ToJson();
        Assert.Contains("\"Theme\": \"Light\"", json);
        Assert.Equal(ThemeChoice.Light, ControlSettings.FromJson(json).Theme);
    }

    [Theory]
    [InlineData("\"Sepia\"")]
    [InlineData("7")]
    public void Settings_UnknownThemeReadsAsSystemAndKeepsTheRest(string value)
    {
        var settings = ControlSettings.FromJson($$"""{ "Theme": {{value}}, "TurzxBrightness": 42 }""");
        Assert.Equal(ThemeChoice.System, settings.Theme);
        Assert.Equal(42, settings.TurzxBrightness);
    }

    [Fact]
    public void Settings_ThemeIsNotPatchableFromTheHub()
    {
        var settings = new ControlSettings();
        ConfigPatcher.ApplyPatch(settings, """{ "theme": "Light", "Theme": "Light" }""", out _);
        Assert.Equal(ThemeChoice.System, settings.Theme);
    }
}
