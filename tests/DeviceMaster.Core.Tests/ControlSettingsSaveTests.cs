using DeviceMaster.Control;

namespace DeviceMaster.Core.Tests;

public class ControlSettingsSaveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dm-save-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void SaveReplacesTheFileWholeAndLeavesNoTempFile()
    {
        var path = Path.Combine(_dir, "config.json");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(_dir).FullName, "config.json"), "{ old");

        new ControlSettings { TurzxScreen = LcdMode.Metrics, TurzxBrightness = 42 }.SaveTo(path);

        var loaded = ControlSettings.FromJson(File.ReadAllText(path));
        Assert.Equal(LcdMode.Metrics, loaded.TurzxScreen);
        Assert.Equal(42, loaded.TurzxBrightness);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void SaveCreatesTheFolder()
    {
        var path = Path.Combine(_dir, "nested", "config.json");
        new ControlSettings().SaveTo(path);
        Assert.True(File.Exists(path));
    }
}
