using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;

namespace Snipium.App.Views;

/// <summary>
/// A borderless, always-on-top card that sizes to its content and sits in a corner of a screen
/// without taking focus: the base of toasts and the capture preview.
/// </summary>
internal class FloatingWindow : Window
{
    private readonly Border _card;
    private PixelPoint? _anchor;

    protected FloatingWindow()
    {
        WindowDecorations = Avalonia.Controls.WindowDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        Opacity = 0;

        _card = new Border
        {
            Margin = new Thickness(14),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12),
            BoxShadow = BoxShadows.Parse("0 6 24 0 #50000000"),
        };
        _card[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ToastBg");
        _card[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("CardLine");
        Content = _card;
    }

    protected object? Card
    {
        get => _card.Child;
        set => _card.Child = value as Control;
    }

    /// <summary>Which screen's bottom-right corner to use (a desktop pixel point on it); the
    /// primary screen when null. <paramref name="stackOffset"/> lifts it above earlier cards.</summary>
    public void PlaceNear(PixelPoint? pointOnScreen, int stackOffset = 0)
    {
        _anchor = pointOnScreen;
        StackOffset = stackOffset;
        if (IsVisible) Reposition();
    }

    public int StackOffset { get; set; }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Reposition();
        Opacity = 1;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (IsVisible) Reposition();
    }

    private void Reposition()
    {
        var screens = Screens;
        var screen = (_anchor is { } a ? screens.ScreenFromPoint(a) : null) ?? screens.Primary ?? screens.All.FirstOrDefault();
        if (screen is null) return;
        var scale = screen.Scaling;
        var area = screen.WorkingArea;
        var w = (int)Math.Ceiling(Bounds.Width * scale);
        var h = (int)Math.Ceiling(Bounds.Height * scale);
        Position = new PixelPoint(area.Right - w, area.Bottom - h - (int)(StackOffset * scale));
    }
}
