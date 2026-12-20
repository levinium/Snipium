using Avalonia.Controls;
using Avalonia.Layout;
using FluentIcons.Avalonia;
using FluentIcons.Common;

namespace Snipium.App.Views;

/// <summary>Small helpers for icon buttons built in code.</summary>
internal static class Ui
{
    public static SymbolIcon Icon(Symbol symbol, double size = 18) => new() { Symbol = symbol, FontSize = size };

    public static StackPanel IconText(Symbol symbol, string text, double size = 16)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        s.Children.Add(Icon(symbol, size));
        s.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return s;
    }

    public static Button ToolButton(Symbol symbol, string tip, Action click, double size = 18)
    {
        var b = new Button { Content = Icon(symbol, size), Classes = { "tool" } };
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    public static Button ActionButton(Symbol symbol, string text, Action click, bool primary = false)
    {
        var b = new Button { Content = IconText(symbol, text), Classes = { "action" } };
        if (primary) b.Classes.Add("primary");
        b.Click += (_, _) => click();
        return b;
    }
}
