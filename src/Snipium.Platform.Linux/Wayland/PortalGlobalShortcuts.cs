using Snipium.Core.Hotkeys;
using Snipium.Core.Platform;
using Tmds.DBus.Protocol;

namespace Snipium.Platform.Linux.Wayland;

/// <summary>
/// Global hotkeys on Wayland through xdg-desktop-portal's GlobalShortcuts portal (KDE Plasma
/// 5.27+/6, GNOME 48+, Hyprland). Wayland deliberately gives apps no way to grab keys
/// themselves; instead the app describes its shortcuts with a preferred trigger and the
/// desktop binds them, possibly after asking the user, who can also change them later in the
/// desktop's settings.
/// See https://flatpak.github.io/xdg-desktop-portal/docs/doc-org.freedesktop.portal.GlobalShortcuts.html
/// <para>
/// A portal session can bind shortcuts only once, so every <see cref="Apply"/> closes the
/// session and opens a new one. Binding may show a dialog, so Apply waits only briefly; if the
/// desktop is still asking the user it returns no failures and the binding finishes in the
/// background.
/// </para>
/// </summary>
internal sealed class PortalGlobalShortcuts : IGlobalHotkeys
{
    private const string Interface = "org.freedesktop.portal.GlobalShortcuts";

    internal const string FallbackAdvice =
        "To use PrintScreen anyway, add a custom shortcut in your desktop's keyboard settings that runs: snipium --capture region";

    private readonly PortalBus _bus;
    private readonly Lazy<string?> _unavailableReason;
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private volatile Dictionary<string, CaptureAction> _actions = new(StringComparer.Ordinal);
    private volatile string? _session;
    private IDisposable? _activatedSubscription;
    private bool _disposed;

    public PortalGlobalShortcuts(PortalBus bus)
    {
        _bus = bus;
        _unavailableReason = new Lazy<string?>(Probe, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public string? UnavailableReason => _unavailableReason.Value;

    public event EventHandler<CaptureAction>? Pressed;

    public bool Suspended { get; set; }

    /// <summary>Reads the portal's <c>version</c> property: it only exists when the desktop's
    /// portal backend implements GlobalShortcuts.</summary>
    private string? Probe()
    {
        const string missing = "Global hotkeys need the desktop's GlobalShortcuts portal, which this Wayland desktop doesn't offer (KDE Plasma 6 and GNOME 48 or newer have it). ";
        try
        {
            var probe = Task.Run(() => _bus.GetPortalPropertyAsync(Interface, "version"));
            return probe.Wait(TimeSpan.FromSeconds(3)) ? null : missing + FallbackAdvice;
        }
        catch (AggregateException ex) when (ex.InnerException is DBusErrorReplyException)
        {
            return missing + FallbackAdvice;
        }
        catch (AggregateException ex)
        {
            return $"Global hotkeys aren't available: couldn't reach the desktop portal ({ex.InnerException?.Message}). {FallbackAdvice}";
        }
    }

    public IReadOnlyList<HotkeyBinding> Apply(IReadOnlyList<HotkeyBinding> bindings)
    {
        var wanted = bindings.Where(b => !b.Hotkey.IsNone).ToList();
        if (UnavailableReason is not null) return wanted;
        var task = Task.Run(() => ApplyAsync(wanted));
        try
        {
            return task.Wait(TimeSpan.FromSeconds(3)) ? task.Result : [];
        }
        catch (AggregateException)
        {
            return wanted;
        }
    }

    private async Task<IReadOnlyList<HotkeyBinding>> ApplyAsync(List<HotkeyBinding> wanted)
    {
        await _applyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return wanted;
            var connection = await _bus.GetConnectionAsync().ConfigureAwait(false);
            await CloseSessionAsync(connection).ConfigureAwait(false);
            _activatedSubscription ??= await SubscribeActivatedAsync(connection).ConfigureAwait(false);
            if (wanted.Count == 0) return [];

            var shortcuts = new List<(string Id, HotkeyBinding Binding, string? Trigger)>();
            foreach (var binding in wanted)
            {
                var id = binding.Action.ToString().ToLowerInvariant();
                for (var n = 2; shortcuts.Any(s => s.Id == id); n++) id = $"{binding.Action.ToString().ToLowerInvariant()}-{n}";
                shortcuts.Add((id, binding, KeyMap.Trigger(binding.Hotkey)));
            }

            var createToken = PortalBus.NewToken();
            var sessionToken = PortalBus.NewToken();
            var created = await _bus.RequestAsync(createToken, c => BuildCreateSession(c, createToken, sessionToken), CancellationToken.None)
                .ConfigureAwait(false);
            if (created.Code != 0 || !created.Results.TryGetValue("session_handle", out var handleValue)) return wanted;
            // The spec admits session_handle was "erroneously implemented as s"; accept both.
            handleValue = PortalBus.Unwrap(handleValue);
            var session = handleValue.Type == VariantValueType.ObjectPath ? handleValue.GetObjectPathAsString() : handleValue.GetString();

            _actions = shortcuts.ToDictionary(s => s.Id, s => s.Binding.Action, StringComparer.Ordinal);
            _session = session;

            var bindToken = PortalBus.NewToken();
            var bound = await _bus.RequestAsync(bindToken, c => BuildBindShortcuts(c, session, shortcuts, bindToken), CancellationToken.None)
                .ConfigureAwait(false);
            if (bound.Code != 0) return wanted;

            var boundIds = new HashSet<string>(StringComparer.Ordinal);
            if (bound.Results.TryGetValue("shortcuts", out var list) && PortalBus.Unwrap(list) is { Type: VariantValueType.Array } array)
            {
                for (var i = 0; i < array.Count; i++) boundIds.Add(PortalBus.Unwrap(array.GetItem(i).GetItem(0)).GetString());
            }
            return shortcuts.Where(s => !boundIds.Contains(s.Id)).Select(s => s.Binding).ToList();
        }
        catch (Exception ex) when (ex is DBusExceptionBase or InvalidOperationException or ObjectDisposedException)
        {
            return wanted;
        }
        finally { _applyGate.Release(); }
    }

    private async Task<IDisposable> SubscribeActivatedAsync(DBusConnection connection)
    {
        var rule = new MatchRule
        {
            Type = MessageType.Signal,
            Interface = Interface,
            Member = "Activated",
            Path = PortalBus.PortalPath,
        };
        return await connection.AddMatchAsync(rule,
            static (m, _) =>
            {
                var reader = m.GetBodyReader();
                var session = reader.ReadObjectPathAsString();
                var id = reader.ReadString();
                return (session, id);
            },
            notification =>
            {
                if (!notification.HasValue || Suspended) return;
                var (session, id) = notification.Value;
                if (session != _session) return;
                if (_actions.TryGetValue(id, out var action)) ThreadPool.QueueUserWorkItem(_ => Pressed?.Invoke(this, action));
            },
            emitOnCapturedContext: false).ConfigureAwait(false);
    }

    private async Task CloseSessionAsync(DBusConnection connection)
    {
        var session = _session;
        _session = null;
        if (session is null) return;
        try
        {
            await connection.CallMethodAsync(PortalBus.Call(connection, PortalBus.PortalService, session, "org.freedesktop.portal.Session", "Close"))
                .ConfigureAwait(false);
        }
        catch (DBusExceptionBase) { }
    }

    private static MessageBuffer BuildCreateSession(DBusConnection connection, string token, string sessionToken)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(PortalBus.PortalService, PortalBus.PortalPath, Interface, "CreateSession", "a{sv}");
        var options = writer.WriteDictionaryStart();
        writer.WriteDictionaryEntryStart();
        writer.WriteString("handle_token");
        writer.WriteVariantString(token);
        writer.WriteDictionaryEntryStart();
        writer.WriteString("session_handle_token");
        writer.WriteVariantString(sessionToken);
        writer.WriteDictionaryEnd(options);
        return writer.CreateMessage();
    }

    private static MessageBuffer BuildBindShortcuts(DBusConnection connection, string session,
        List<(string Id, HotkeyBinding Binding, string? Trigger)> shortcuts, string token)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(PortalBus.PortalService, PortalBus.PortalPath, Interface, "BindShortcuts", "oa(sa{sv})sa{sv}");
        writer.WriteObjectPath(session);
        var array = writer.WriteArrayStart(DBusType.Struct);
        foreach (var (id, binding, trigger) in shortcuts)
        {
            writer.WriteStructureStart();
            writer.WriteString(id);
            var props = writer.WriteDictionaryStart();
            writer.WriteDictionaryEntryStart();
            writer.WriteString("description");
            writer.WriteVariantString(KeyMap.Describe(binding.Action));
            if (trigger is not null)
            {
                writer.WriteDictionaryEntryStart();
                writer.WriteString("preferred_trigger");
                writer.WriteVariantString(trigger);
            }
            writer.WriteDictionaryEnd(props);
        }
        writer.WriteArrayEnd(array);
        writer.WriteString(""); // parent window
        var options = writer.WriteDictionaryStart();
        writer.WriteDictionaryEntryStart();
        writer.WriteString("handle_token");
        writer.WriteVariantString(token);
        writer.WriteDictionaryEnd(options);
        return writer.CreateMessage();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _activatedSubscription?.Dispose();
        var session = _session;
        _session = null;
        if (session is null) return;
        // Best effort and bounded: the session also ends when our bus connection closes.
        try
        {
            Task.Run(async () =>
            {
                var connection = await _bus.GetConnectionAsync().ConfigureAwait(false);
                await connection.CallMethodAsync(PortalBus.Call(connection, PortalBus.PortalService, session, "org.freedesktop.portal.Session", "Close"))
                    .ConfigureAwait(false);
            }).Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException) { }
    }
}
