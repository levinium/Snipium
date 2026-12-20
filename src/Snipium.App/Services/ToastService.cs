using Avalonia;
using Snipium.App.Views;

namespace Snipium.App.Services;

/// <summary>Shows toasts stacked in the screen corner, newest at the bottom.</summary>
internal sealed class ToastService
{
    private readonly List<ToastWindow> _open = [];

    /// <summary>Set false by the "Show notifications" setting; errors still show.</summary>
    public bool Enabled { get; set; } = true;

    public void Show(string title, string? message = null, IReadOnlyList<(string Label, Action Run)>? actions = null, PixelPoint? near = null, bool important = false)
    {
        if (!Enabled && !important) return;
        var toast = new ToastWindow(title, message, actions ?? [], TimeSpan.FromSeconds(actions is { Count: > 0 } ? 8 : 4));
        toast.Closed += (_, _) => { _open.Remove(toast); Restack(); };
        _open.Add(toast);
        Restack(near);
        toast.Show();
    }

    private void Restack(PixelPoint? near = null)
    {
        var offset = 0;
        for (var i = _open.Count - 1; i >= 0; i--)
        {
            _open[i].PlaceNear(near, offset);
            offset += (int)(_open[i].Bounds.Height > 0 ? _open[i].Bounds.Height - 14 : 90);
        }
    }
}
