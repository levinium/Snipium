using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Snipium.App.Views;

/// <summary>"Capturing in 3… 2… 1…" in the corner, for menus and hover states that vanish when
/// a key is pressed. Esc-free by design: click it to cancel nothing, it just counts.</summary>
internal sealed class CountdownWindow : FloatingWindow
{
    private readonly TaskCompletionSource _done = new();
    private readonly TextBlock _number;
    private int _left;

    public CountdownWindow(int seconds)
    {
        _left = seconds;
        _number = new TextBlock { FontSize = 34, FontWeight = FontWeight.Bold, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
        var stack = new StackPanel { Spacing = 2, Width = 160 };
        stack.Children.Add(new TextBlock { Text = "Capturing in", Classes = { "hint" }, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center });
        stack.Children.Add(_number);
        Card = stack;
        Update();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            _left--;
            if (_left <= 0)
            {
                timer.Stop();
                Close();
                _done.TrySetResult();
            }
            else
            {
                Update();
            }
        };
        Opened += (_, _) => timer.Start();
    }

    public Task Done => _done.Task;

    private void Update() => _number.Text = _left.ToString(System.Globalization.CultureInfo.CurrentCulture);
}
