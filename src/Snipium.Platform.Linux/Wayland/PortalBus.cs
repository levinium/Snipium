using Tmds.DBus.Protocol;

namespace Snipium.Platform.Linux.Wayland;

/// <summary>
/// Snipium's connection to the session bus, for xdg-desktop-portal and the file manager.
/// Opened on first use. Portal methods that involve the user (or could) don't answer directly:
/// they return a Request object path and later emit <c>org.freedesktop.portal.Request.Response</c>
/// on it. <see cref="RequestAsync"/> wraps that pattern, subscribing before the call as the
/// portal documentation requires, so a fast response can't be missed.
/// See https://flatpak.github.io/xdg-desktop-portal/docs/doc-org.freedesktop.portal.Request.html
/// </summary>
internal sealed class PortalBus : IDisposable
{
    public const string PortalService = "org.freedesktop.portal.Desktop";
    public const string PortalPath = "/org/freedesktop/portal/desktop";

    /// <summary>
    /// The app id Snipium registers for itself with the portal (host apps have no sandbox id).
    /// GNOME needs it to name the app in permission dialogs and for GlobalShortcuts; it should
    /// match the installed .desktop file name (<c>io.github.levinium.Snipium.desktop</c>).
    /// </summary>
    public const string AppId = "io.github.levinium.Snipium";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private DBusConnection? _connection;
    private bool _disposed;

    public async Task<DBusConnection> GetConnectionAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_connection is not null) return _connection;
            var address = DBusAddress.Session ?? throw new InvalidOperationException("No D-Bus session bus (DBUS_SESSION_BUS_ADDRESS isn't set).");
            var connection = new DBusConnection(address);
            try
            {
                await connection.ConnectAsync().ConfigureAwait(false);
            }
            catch
            {
                connection.Dispose();
                throw;
            }
            await TryRegisterAppIdAsync(connection).ConfigureAwait(false);
            _connection = connection;
            return connection;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// xdg-desktop-portal 1.19+ lets unsandboxed apps declare their app id with
    /// <c>org.freedesktop.host.portal.Registry.Register</c>; it must be the first portal call on
    /// the connection. Older portals don't have it, which is fine: we just stay anonymous.
    /// </summary>
    private static async Task TryRegisterAppIdAsync(DBusConnection connection)
    {
        try
        {
            await connection.CallMethodAsync(Build(connection)).ConfigureAwait(false);
        }
        catch (DBusErrorReplyException) { }

        static MessageBuffer Build(DBusConnection connection)
        {
            using var writer = connection.GetMessageWriter();
            writer.WriteMethodCallHeader(PortalService, PortalPath, "org.freedesktop.host.portal.Registry", "Register", "sa{sv}");
            writer.WriteString(AppId);
            var dict = writer.WriteDictionaryStart();
            writer.WriteDictionaryEnd(dict);
            return writer.CreateMessage();
        }
    }

    /// <summary>A method call with no arguments. (MessageWriter is a ref struct, so messages
    /// are always built in small synchronous helpers like this one, never across an await.)</summary>
    public static MessageBuffer Call(DBusConnection connection, string destination, string path, string @interface, string member)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(destination, path, @interface, member);
        return writer.CreateMessage();
    }

    /// <summary>Strips any variant wrapping, so a{sv} values can be inspected by their real
    /// type whether or not the reader already unwrapped them.</summary>
    public static VariantValue Unwrap(VariantValue value)
    {
        while (value.Type == VariantValueType.Variant) value = value.GetVariantValue();
        return value;
    }

    public static string NewToken() => "snipium" + Guid.NewGuid().ToString("N");

    /// <summary>/org/freedesktop/portal/desktop/request/SENDER/TOKEN, SENDER being our unique
    /// name without the leading ':' and with '.' replaced by '_'.</summary>
    public static string RequestPath(DBusConnection connection, string token) =>
        $"{PortalPath}/request/{(connection.UniqueName ?? "").TrimStart(':').Replace('.', '_')}/{token}";

    /// <summary>Makes a Request-returning portal call and waits for its Response.
    /// <paramref name="writeCall"/> writes the whole method call, including an options entry
    /// <c>handle_token</c> = <paramref name="token"/>.</summary>
    public async Task<(uint Code, Dictionary<string, VariantValue> Results)> RequestAsync(
        string token, Func<DBusConnection, MessageBuffer> writeCall, CancellationToken cancellationToken)
    {
        var connection = await GetConnectionAsync().ConfigureAwait(false);
        var expectedPath = RequestPath(connection, token);
        var response = new TaskCompletionSource<(uint, Dictionary<string, VariantValue>)>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var subscription = await SubscribeResponseAsync(connection, expectedPath, response).ConfigureAwait(false);
        var handle = await connection.CallMethodAsync(writeCall(connection), static (m, _) => m.GetBodyReader().ReadObjectPathAsString(), null)
            .ConfigureAwait(false);

        // Portals older than 0.9 didn't use the predictable path; listen on the one returned.
        using var fallback = handle != expectedPath
            ? await SubscribeResponseAsync(connection, handle, response).ConfigureAwait(false)
            : null;

        await using var registration = cancellationToken.Register(() =>
        {
            if (response.TrySetCanceled(cancellationToken)) _ = CloseRequestAsync(connection, handle);
        });
        return await response.Task.ConfigureAwait(false);
    }

    private static ValueTask<IDisposable> SubscribeResponseAsync(DBusConnection connection, string path,
        TaskCompletionSource<(uint, Dictionary<string, VariantValue>)> response)
    {
        var rule = new MatchRule
        {
            Type = MessageType.Signal,
            Interface = "org.freedesktop.portal.Request",
            Member = "Response",
            Path = path,
        };
        return connection.AddMatchAsync(rule,
            static (m, _) =>
            {
                var reader = m.GetBodyReader();
                var code = reader.ReadUInt32();
                var results = reader.ReadDictionaryOfStringToVariantValue();
                return (code, results);
            },
            notification =>
            {
                if (notification.HasValue) response.TrySetResult(notification.Value);
                else if (notification.Exception is { } ex) response.TrySetException(ex);
            },
            emitOnCapturedContext: false);
    }

    private static async Task CloseRequestAsync(DBusConnection connection, string handle)
    {
        try
        {
            await connection.CallMethodAsync(Call(connection, PortalService, handle, "org.freedesktop.portal.Request", "Close")).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DBusErrorReplyException or DBusConnectionClosedException or ObjectDisposedException) { }
    }

    /// <summary>org.freedesktop.DBus.Properties.Get on the portal object.</summary>
    public async Task<VariantValue> GetPortalPropertyAsync(string @interface, string property)
    {
        var connection = await GetConnectionAsync().ConfigureAwait(false);
        return await connection.CallMethodAsync(Build(connection, @interface, property), static (m, _) => m.GetBodyReader().ReadVariantValue(), null)
            .ConfigureAwait(false);

        static MessageBuffer Build(DBusConnection connection, string @interface, string property)
        {
            using var writer = connection.GetMessageWriter();
            writer.WriteMethodCallHeader(PortalService, PortalPath, "org.freedesktop.DBus.Properties", "Get", "ss");
            writer.WriteString(@interface);
            writer.WriteString(property);
            return writer.CreateMessage();
        }
    }

    public void Dispose()
    {
        // Bounded: a connect attempt stuck on a dead bus mustn't hang app shutdown.
        var entered = _gate.Wait(TimeSpan.FromSeconds(2));
        try
        {
            _disposed = true;
            _connection?.Dispose();
            _connection = null;
        }
        finally { if (entered) _gate.Release(); }
    }
}
