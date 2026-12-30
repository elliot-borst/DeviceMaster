namespace DeviceMaster.Control;

/// <summary>The Windows app's colours (#267): following Windows' app mode, or always light or dark.</summary>
public enum ThemeChoice
{
    System,
    Light,
    Dark,
}

public static class ThemeChoices
{
    /// <summary>
    /// Whether the window is dark: Light and Dark as chosen; System follows Windows' "apps use light theme"
    /// (<paramref name="windowsAppsUseLight"/>), and is dark when that can't be read.
    /// </summary>
    public static bool UseDark(ThemeChoice choice, bool? windowsAppsUseLight) => choice switch
    {
        ThemeChoice.Light => false,
        ThemeChoice.Dark => true,
        _ => windowsAppsUseLight != true,
    };
}

/// <summary>A theme this build doesn't know reads as <see cref="ThemeChoice.System"/>.</summary>
public sealed class ThemeChoiceJsonConverter() : LenientEnumConverter<ThemeChoice>(ThemeChoice.System);
