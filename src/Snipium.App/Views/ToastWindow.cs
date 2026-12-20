using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Snipium.App.Views;

/// <summary>A short message in the screen corner ("Saved to Downloads", "Text copied"), with
/// optional buttons. Closes itself; pointing at it keeps it open.</summary>
internal sealed class ToastWindow : FloatingWindow
{
    private readonly DispatcherTimer _timer;

    public ToastWindow(string title, string? message, IReadOnlyList<(string Label, Action Run)> actions, TimeSpan duration)
    {
        var stack = new StackPanel { Spacing = 4, MaxWidth = 340 };
        stack.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 14, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(message))
        {
            stack.Children.Add(new TextBlock { Text = message, Classes = { "hint" }, MaxLines = 6, TextTrimming = TextTrimming.CharacterEllipsis });
        }
        if (actions.Count > 0)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
            foreach (var (label, run) in actions)
            {
                var b = new Button { Content = label, Padding = new Thickness(10, 4) };
                b.Click += (_, _) => { run(); Close(); };
                row.Children.Add(b);
            }
            stack.Children.Add(row);
        }
        Card = stack;
        MinWidth = 260;

        _timer = new DispatcherTimer { Interval = duration };
        _timer.Tick += (_, _) => Close();
        PointerEntered += (_, _) => _timer.Stop();
        PointerExited += (_, _) => _timer.Start();
        PointerPressed += (_, e) =>
        {
            if (e.Source is not Button && e.Source is Visual v && v.FindAncestorOfType<Button>() is null) Close();
        };
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _timer.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        base.OnClosed(e);
    }
}

internal static class VisualExtensions
{
    public static T? FindAncestorOfType<T>(this Visual visual) where T : class
    {
        for (var v = visual.GetVisualParent(); v is not null; v = v.GetVisualParent())
        {
            if (v is T t) return t;
        }
        return null;
    }

    private static Visual? GetVisualParent(this Visual v) => Avalonia.VisualTree.VisualExtensions.GetVisualParent(v);
}
