using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Snipium.App.Views;

/// <summary>A small modal OK/Cancel dialog around any content.</summary>
internal static class Dialog
{
    public static async Task<bool> ShowAsync(Window owner, string title, Control body, string ok)
    {
        var result = false;
        var window = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        var okButton = new Button { Content = ok, Classes = { "accent" }, IsDefault = true, MinWidth = 90 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90 };
        okButton.Click += (_, _) => { result = true; window.Close(); };
        cancel.Click += (_, _) => window.Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(okButton);
        buttons.Children.Add(cancel);
        window.Content = new StackPanel { Margin = new Thickness(20), Children = { body, buttons } };
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
        await window.ShowDialog(owner);
        return result;
    }

    /// <summary>
    /// Several answers, the first the default (accent). Returns the index of the button
    /// pressed, or -1 if the dialog was closed or Esc pressed.
    /// </summary>
    public static async Task<int> ChooseAsync(Window owner, string title, Control body, params string[] answers)
    {
        var result = -1;
        var window = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        for (var i = 0; i < answers.Length; i++)
        {
            var index = i;
            var b = new Button { Content = answers[i], MinWidth = 90, IsDefault = i == 0 };
            if (i == 0) b.Classes.Add("accent");
            b.Click += (_, _) => { result = index; window.Close(); };
            buttons.Children.Add(b);
        }
        window.Content = new StackPanel { Margin = new Thickness(20), Children = { body, buttons } };
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
        await window.ShowDialog(owner);
        return result;
    }
}
