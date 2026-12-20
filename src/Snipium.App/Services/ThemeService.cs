using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Snipium.Core.Settings;

namespace Snipium.App.Services;

internal static class ThemeService
{
    public static void Apply(Application app, AppSettings settings)
    {
        app.RequestedThemeVariant = settings.Theme switch
        {
            ThemeChoice.Light => ThemeVariant.Light,
            ThemeChoice.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };

        // The accent the user picked, in every shade Fluent's controls look up.
        if (Color.TryParse(settings.AccentColor, out var accent))
        {
            app.Resources["SystemAccentColor"] = accent;
            app.Resources["SystemAccentColorDark1"] = Shade(accent, -0.12);
            app.Resources["SystemAccentColorDark2"] = Shade(accent, -0.24);
            app.Resources["SystemAccentColorDark3"] = Shade(accent, -0.36);
            app.Resources["SystemAccentColorLight1"] = Shade(accent, 0.15);
            app.Resources["SystemAccentColorLight2"] = Shade(accent, 0.30);
            app.Resources["SystemAccentColorLight3"] = Shade(accent, 0.45);
        }
    }

    private static Color Shade(Color c, double amount)
    {
        static byte Mix(byte v, double a) => (byte)Math.Clamp(a >= 0 ? v + (255 - v) * a : v * (1 + a), 0, 255);
        return Color.FromArgb(c.A, Mix(c.R, amount), Mix(c.G, amount), Mix(c.B, amount));
    }
}
