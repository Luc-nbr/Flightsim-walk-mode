using System.Net.WebSockets;
using System.Text.Json;

namespace WalkMode;

public sealed record ChaseView(string Guid, string Name, string Aircraft, JsonElement Raw);

/// <summary>
/// Client for the ChasePlane WebSocket API, version 2. The reference is installed with ChasePlane:
/// Community\p42-util-chaseplane\documentation\ChasePlane-WebSocket-API.md.
/// </summary>
public sealed class ChasePlaneClient : IViewSwitcher
{
    private const int SupportedVersion = 2, MaxMessage = 1024 * 1024;

    private readonly Settings _settings;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private volatile ClientWebSocket? _socket;
    private volatile IReadOnlyList<ChaseView> _views = Array.Empty<ChaseView>();
    private volatile string _currentGuid = "";
    private bool _viewsLoaded;
    private JsonElement? _lastState;
    private int _requestId;

    public ChasePlaneClient(Settings settings) => _settings = settings;

    public event Action? Changed;
    public event Action<string>? Log;

    /// <summary>Gives the sim time to hand the camera back to ChasePlane before a view is requested.</summary>
    public TimeSpan ActivateDelay { get; set; } = TimeSpan.FromMilliseconds(150);

    public bool Connected => _socket?.State == WebSocketState.Open;
    public IReadOnlyList<ChaseView> Views => _views;

    public (string Guid, string Name)? CurrentView =>
        _views.FirstOrDefault(v => v.Guid == _currentGuid) is { } v ? (v.Guid, v.Name) : null;

    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var socket = new ClientWebSocket();
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    await socket.ConnectAsync(new Uri(_settings.ChasePlaneUrl), timeout.Token);
                }
                _socket = socket;
                await SendAsync(new { message = "api_connect", payload = new { client_name = "WalkMode" } }, stop);
                Log?.Invoke("ChasePlane verbonden");
                Changed?.Invoke();
                await ReceiveAsync(socket, stop);
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or UriFormatException
                                          or IOException or ArgumentException or InvalidOperationException)
            {
                if (_socket != null) Log?.Invoke("ChasePlane: " + e.Message);
            }
            bool wasConnected = _socket != null;
            _socket = null;
            _views = Array.Empty<ChaseView>();
            _currentGuid = "";
            _viewsLoaded = false;
            _lastState = null;
            if (wasConnected) Changed?.Invoke();
            try { await Task.Delay(TimeSpan.FromSeconds(3), stop); }
            catch (OperationCanceledException) { }
        }
    }

    public bool Activate(string viewGuid)
    {
        var view = _views.FirstOrDefault(v => v.Guid == viewGuid);
        if (view == null || !Connected) return false;
        _ = ActivateAsync(view);
        return true;
    }

    private async Task ActivateAsync(ChaseView view)
    {
        try
        {
            await Task.Delay(ActivateDelay);
            // The view goes back exactly as ChasePlane sent it, including fields this client does not know.
            await SendAsync(new { message = "cam_set_position", payload = view.Raw }, CancellationToken.None);
            _currentGuid = view.Guid;
        }
        catch (Exception e) when (e is WebSocketException or InvalidOperationException)
        {
            Log?.Invoke("ChasePlane: " + e.Message);
        }
    }

    public Task RequestViewsAsync(CancellationToken stop = default) => SendAsync(new
    {
        message = "api_request",
        request_id = "get_views_" + Interlocked.Increment(ref _requestId),
        command = "get_views",
    }, stop);

    private async Task SendAsync(object message, CancellationToken stop)
    {
        await _sendLock.WaitAsync(stop);
        try
        {
            if (_socket is { State: WebSocketState.Open } socket)
                await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, stop);
        }
        finally { _sendLock.Release(); }
    }

    private async Task ReceiveAsync(ClientWebSocket socket, CancellationToken stop)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(), stop);
            if (part.MessageType == WebSocketMessageType.Close) return;
            message.Write(buffer, 0, part.Count);
            if (message.Length > 16 * MaxMessage) throw new IOException("bericht is te groot");
            if (!part.EndOfMessage) continue;
            var bytes = message.ToArray();
            message.SetLength(0);
            try
            {
                using var json = JsonDocument.Parse(bytes);
                await HandleAsync(json.RootElement, stop);
            }
            catch (JsonException) { }
        }
    }

    private async Task HandleAsync(JsonElement root, CancellationToken stop)
    {
        var payload = Property(root, "payload");
        switch (Text(root, "message"))
        {
            case "api_version":
                if (Property(payload, "version") is { ValueKind: JsonValueKind.Number } version
                    && version.TryGetInt32(out int number) && number != SupportedVersion)
                    Log?.Invoke($"ChasePlane gebruikt API-versie {number}; getest is versie {SupportedVersion}");
                break;
            case "cam_mode_set":
                bool ready = Property(payload, "views_loaded")?.ValueKind == JsonValueKind.True;
                SetCurrent(payload);
                // The list changes with the aircraft; ChasePlane then reports false and true again.
                if (ready && (!_viewsLoaded || _views.Count == 0)) await RequestViewsAsync(stop);
                _viewsLoaded = ready;
                break;
            case "camera_runtime_state":
                SetCurrent(payload);
                break;
            case "api_reply":
                // The list is in the payload itself or one level deeper.
                var list = Property(payload, "views") is null ? Property(payload, "payload") : payload;
                if (Property(list, "views") is { ValueKind: JsonValueKind.Array } views) SetViews(list, views);
                break;
        }
    }

    private void SetViews(JsonElement? list, JsonElement views)
    {
        string aircraft = Text(Property(list, "metadata"), "aircraft_readable");
        var all = views.EnumerateArray()
            .Select(v => new ChaseView(Text(v, "guid"), Text(v, "name"), Text(v, "aircraft_readable"), v.Clone()))
            .Where(v => v.Guid.Length > 0).ToList();
        _views = all.Where(v => aircraft.Length == 0 || v.Aircraft.Length == 0
            || v.Aircraft.Equals(aircraft, StringComparison.OrdinalIgnoreCase)).ToList();
        SetCurrent(_lastState); // The active view may have been reported before the list was known.
        Changed?.Invoke();
    }

    /// <summary>Finds the active view by looking for the id of a known view anywhere in the event.</summary>
    private void SetCurrent(JsonElement? payload)
    {
        if (payload is not { } p) return;
        _lastState = p.Clone();
        var known = _views.Select(v => v.Guid).ToHashSet();
        if (FindGuid(p, known) is { } guid) _currentGuid = guid;
    }

    private static string? FindGuid(JsonElement e, HashSet<string> known) => e.ValueKind switch
    {
        JsonValueKind.String => known.Contains(e.GetString()!) ? e.GetString() : null,
        JsonValueKind.Object => e.EnumerateObject().Select(p => FindGuid(p.Value, known)).FirstOrDefault(g => g != null),
        _ => null, // Arrays list many views, not the active one.
    };

    private static JsonElement? Property(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var value) ? value : null;

    private static string Text(JsonElement? e, string name) =>
        Property(e, name) is { ValueKind: JsonValueKind.String } value ? value.GetString()! : "";
}
