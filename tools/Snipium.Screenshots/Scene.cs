using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using PixelRect = Snipium.Core.Imaging.PixelRect;

/// <summary>The made-up desktop: a wallpaper, a chat window behind, the booking page in front and
/// a taskbar.</summary>
internal static class Desktop
{
    public static Control Build(BookingPage page, PixelRect app)
    {
        var canvas = new Canvas
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#061E26"), 0),
                    new GradientStop(Color.Parse("#0B4F59"), 0.55),
                    new GradientStop(Color.Parse("#2E7F78"), 1),
                },
            },
        };

        // Soft shapes in the wallpaper.
        canvas.Children.Add(Place(new Ellipse { Width = 900, Height = 900, Fill = new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255)) }, 900, -300));
        canvas.Children.Add(Place(new Ellipse { Width = 600, Height = 600, Fill = new SolidColorBrush(Color.FromArgb(0x12, 255, 255, 255)) }, -200, 500));

        var chat = Window("Team chat", ChatBody(), 380, 420);
        canvas.Children.Add(Place(chat, 1180, 300));

        var appWindow = Window("Northwind Travel — Checkout", page, app.Width, app.Height);
        canvas.Children.Add(Place(appWindow, app.X, app.Y));

        var taskbar = new Border
        {
            Width = 1600,
            Height = 48,
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x1C, 0x1F, 0x24)),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 10,
                Children = { Dot("#0F7F8C"), Dot("#3B82F6"), Dot("#F59E0B"), Dot("#8B5CF6"), Dot("#22C55E") },
            },
        };
        canvas.Children.Add(Place(taskbar, 0, 900 - 48));
        var clock = new TextBlock { Text = "10:42", FontSize = 13, Foreground = new SolidColorBrush(Color.Parse("#E5E7EB")) };
        canvas.Children.Add(Place(clock, 1540, 900 - 33));
        return canvas;
    }

    private static Control Dot(string colour) => new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.Parse(colour)) };

    private static T Place<T>(T c, double x, double y) where T : Control
    {
        Canvas.SetLeft(c, x);
        Canvas.SetTop(c, y);
        return c;
    }

    /// <summary>A plain window: title bar with the usual three buttons, white body.</summary>
    private static Control Window(string title, Control body, double width, double height)
    {
        var bar = new DockPanel { Height = 36, Background = new SolidColorBrush(Color.Parse("#2B2D31")) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 22, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var glyph in new[] { "—", "☐", "✕" })
        {
            buttons.Children.Add(new TextBlock { Text = glyph, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#A1A1AA")) });
        }
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(new TextBlock { Text = title, FontSize = 13, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.Parse("#E5E7EB")) });

        var dock = new DockPanel { Background = new SolidColorBrush(Color.Parse("#202328")) };
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);
        dock.Children.Add(body);
        return new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)),
            BoxShadow = BoxShadows.Parse("0 12 40 0 #55000000"),
            Child = dock,
        };
    }

    private static Control ChatBody()
    {
        var stack = new StackPanel { Margin = new Thickness(16), Spacing = 12 };
        void Message(string who, string text, string colour)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            row.Children.Add(new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = new SolidColorBrush(Color.Parse(colour)), VerticalAlignment = VerticalAlignment.Top });
            var words = new StackPanel { Spacing = 2, Width = 290 };
            words.Children.Add(new TextBlock { Text = who, FontWeight = FontWeight.SemiBold, FontSize = 13, Foreground = new SolidColorBrush(Color.Parse("#F3F4F6")) });
            words.Children.Add(new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#C4C7CC")) });
            row.Children.Add(words);
            stack.Children.Add(row);
        }
        Message("Sam", "Can you book Lisbon for the offsite? Same dates as the invite.", "#F59E0B");
        Message("Priya", "Use the company card please, not your own. Thanks!", "#8B5CF6");
        Message("You", "On it, sending a screenshot before I confirm.", "#0F7F8C");
        return stack;
    }
}

/// <summary>A made-up travel checkout page, with made-up personal details to hide.</summary>
internal sealed class BookingPage : Border
{
    private static readonly IBrush Ink = new SolidColorBrush(Color.Parse("#F3F4F6"));
    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#9CA3AF"));
    private static readonly IBrush Line = new SolidColorBrush(Color.Parse("#34373D"));
    private static readonly IBrush Brand = new SolidColorBrush(Color.Parse("#3B82F6"));

    /// <summary>The parts the markup points at.</summary>
    public Dictionary<string, Control> Spots { get; } = [];

    public BookingPage()
    {
        Background = new SolidColorBrush(Color.Parse("#202328"));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,330"), Margin = new Thickness(40, 26, 32, 24) };

        var form = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 36, 0) };
        form.Children.Add(new TextBlock { Text = "Checkout", FontSize = 26, FontWeight = FontWeight.Bold, Foreground = Ink });
        form.Children.Add(Section("Traveller"));
        form.Children.Add(Row(Field("Full name", "Jordan Smith"), Field("Phone", "+1 (555) 013-2748", "phone")));
        form.Children.Add(Field("Email", "jordan.smith@example.com", "email"));
        form.Children.Add(Section("Trip"));
        form.Children.Add(Row(Field("Dates", "12 – 15 May 2027", "dates"), Field("Guests", "1 adult")));
        form.Children.Add(Section("Payment"));
        form.Children.Add(Row(Field("Card number", "4111 1111 1111 1111", "card"), Field("Expires", "08/29")));
        grid.Children.Add(form);

        var summary = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = Line,
            Padding = new Thickness(20),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 46, 0, 0),
        };
        Spots["summary"] = summary;
        var s = new StackPanel { Spacing = 10 };
        s.Children.Add(new Border
        {
            Height = 110,
            CornerRadius = new CornerRadius(8),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#F59E0B"), 0), new GradientStop(Color.Parse("#EC4899"), 1) },
            },
            Child = new TextBlock { Text = "Lisbon", FontSize = 24, FontWeight = FontWeight.Bold, Foreground = Brushes.White, Margin = new Thickness(16), VerticalAlignment = VerticalAlignment.Bottom },
        });
        s.Children.Add(new TextBlock { Text = "Casa do Rio · 3 nights", FontWeight = FontWeight.SemiBold, Foreground = Ink, FontSize = 15 });
        s.Children.Add(Price("3 nights × €204", "€612.00"));
        s.Children.Add(Price("City tax", "€12.00"));
        s.Children.Add(Price("Service fee", "€60.40"));
        s.Children.Add(new Border { Height = 1, Background = Line, Margin = new Thickness(0, 4) });
        var total = Price("Total", "€684.40", bold: true);
        Spots["total"] = total;
        s.Children.Add(total);
        var confirm = new Border
        {
            Height = 44,
            CornerRadius = new CornerRadius(8),
            Background = Brand,
            Margin = new Thickness(0, 6, 0, 0),
            Child = new TextBlock { Text = "Confirm booking", Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        Spots["confirm"] = confirm;
        s.Children.Add(confirm);
        s.Children.Add(new TextBlock { Text = "Free cancellation until 5 May", FontSize = 12, Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Center });
        summary.Child = s;
        Grid.SetColumn(summary, 1);
        grid.Children.Add(summary);
        Child = grid;
    }

    private static Control Section(string text) =>
        new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Ink, Margin = new Thickness(0, 10, 0, 0) };

    private static Control Row(Control a, Control b)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,16,*") };
        g.Children.Add(a);
        Grid.SetColumn(b, 2);
        g.Children.Add(b);
        return g;
    }

    private Control Field(string label, string value, string? spot = null)
    {
        var box = new Border
        {
            Height = 40,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.Parse("#3F434A")),
            Background = new SolidColorBrush(Color.Parse("#25282D")),
            Padding = new Thickness(12, 0),
            Child = new TextBlock { Text = value, FontSize = 15, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center },
        };
        if (spot is not null) Spots[spot] = box;
        return new StackPanel
        {
            Spacing = 4,
            Children = { new TextBlock { Text = label, FontSize = 12, Foreground = Muted }, box },
        };
    }

    private static Control Price(string what, string amount, bool bold = false)
    {
        var d = new DockPanel();
        var right = new TextBlock { Text = amount, Foreground = Ink, FontSize = bold ? 17 : 14, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal };
        DockPanel.SetDock(right, Dock.Right);
        d.Children.Add(right);
        d.Children.Add(new TextBlock { Text = what, Foreground = bold ? Ink : Muted, FontSize = bold ? 17 : 14, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal });
        return d;
    }
}
