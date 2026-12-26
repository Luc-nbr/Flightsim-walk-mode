using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Xunit;

namespace WalkMode.Tests;

public class ChasePlaneTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Connects_lists_views_and_opens_one(bool nestedReply)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var (listener, url) = Listen();
        using var _ = listener;
        var client = new ChasePlaneClient(new Settings { ChasePlaneUrl = url }) { ActivateDelay = TimeSpan.Zero };
        var run = client.RunAsync(stop.Token);
        var server = (await (await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;

        var hello = await Receive(server);
        Assert.Equal("api_connect", hello.GetProperty("message").GetString());
        Assert.Equal("WalkMode", hello.GetProperty("payload").GetProperty("client_name").GetString());
        await Send(server, """{"message":"api_version","payload":{"version":2}}""");
        await Send(server, "geen json");
        await Send(server, """{"message":"cam_mode_set","payload":{"views_loaded":true,"view":{"guid":"b"}}}""");

        var request = await Receive(server);
        Assert.Equal("get_views", request.GetProperty("command").GetString());
        string filler = new('x', 200_000); // Larger than one receive buffer.
        string list = """{"metadata":{"aircraft_readable":"A320"},"views":[""" +
            """{"guid":"a","name":"Captain","aircraft_readable":"A320","onbekend":{"x":1.5},"filler":"FILL"},""" +
            """{"guid":"b","name":"Galley","aircraft_readable":"A320"},{"guid":"c","name":"X","aircraft_readable":"C172"}]}""";
        list = list.Replace("FILL", filler);
        string id = request.GetProperty("request_id").GetString()!;
        await Send(server, nestedReply
            ? """{"message":"api_reply","payload":{"message":"get_views","payload":""" + list + "}}"
            : """{"message":"api_reply","request_id":"ID","payload":""".Replace("ID", id) + list + "}");
        while (client.Views.Count == 0) await Task.Delay(10, stop.Token);

        Assert.Equal(new[] { "a", "b" }, client.Views.Select(v => v.Guid));
        Assert.Equal(("b", "Galley"), client.CurrentView);
        Assert.False(client.Activate("c"));
        Assert.True(client.Activate("a"));
        var set = await Receive(server);
        Assert.Equal("cam_set_position", set.GetProperty("message").GetString());
        Assert.Equal(1.5, set.GetProperty("payload").GetProperty("onbekend").GetProperty("x").GetDouble());

        stop.Cancel();
        await run;
        Assert.False(client.Connected);
    }

    private static (HttpListener, string) Listen()
    {
        for (int port = 28652; ; port++)
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://localhost:{port}/");
            try { listener.Start(); return (listener, $"ws://localhost:{port}/"); }
            catch (HttpListenerException) when (port < 28700) { }
        }
    }

    private static Task Send(WebSocket socket, string text) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<JsonElement> Receive(WebSocket socket)
    {
        var buffer = new byte[1024 * 1024];
        int length = 0;
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(length), CancellationToken.None);
            length += part.Count;
            if (part.EndOfMessage) return JsonDocument.Parse(buffer.AsMemory(0, length)).RootElement.Clone();
        }
    }
}
