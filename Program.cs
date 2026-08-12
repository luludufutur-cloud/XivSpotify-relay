using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

// Minimal relay: rooms of WebSocket clients that broadcast small JSON control
// messages to each other ("play video X at position Y", "pause", roster).
// Deliberately dumb and stateless beyond "who's in which room" -- no audio
// ever passes through this process, just playback-sync signaling.

var builder = WebApplication.CreateBuilder(args);
// Render (and most free PaaS hosts) assign the port to listen on via the PORT
// env var instead of letting you pick one; fall back to 5080 for local runs.
var port = Environment.GetEnvironmentVariable("PORT") ?? "5080";
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
var app = builder.Build();
app.UseWebSockets();

var rooms = new ConcurrentDictionary<string, ConcurrentDictionary<Guid, (WebSocket Socket, string Name)>>();

app.Map("/", async context =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = 400;
        return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var connectionId = Guid.NewGuid();
    string? joinedRoom = null;

    var buffer = new byte[16 * 1024];
    try
    {
        var closedByPeer = false;
        while (!closedByPeer && socket.State == WebSocketState.Open)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, CancellationToken.None);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    closedByPeer = true;
                    break;
                }

                ms.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            if (closedByPeer)
            {
                break;
            }

            var json = Encoding.UTF8.GetString(ms.ToArray());
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var room = root.GetProperty("Room").GetString() ?? "default";
            var type = root.GetProperty("Type").GetString();

            var members = rooms.GetOrAdd(room, _ => new ConcurrentDictionary<Guid, (WebSocket, string)>());

            if (type == "Join")
            {
                var name = root.TryGetProperty("SenderName", out var n) ? n.GetString() ?? "?" : "?";
                members[connectionId] = (socket, name);
                joinedRoom = room;
                await BroadcastRosterAsync(members, room);
                continue;
            }

            // Relay every other message verbatim to the rest of the room.
            await BroadcastRawAsync(members, connectionId, json);
        }
    }
    catch (Exception)
    {
        // connection dropped; fall through to cleanup below
    }
    finally
    {
        if (joinedRoom is not null && rooms.TryGetValue(joinedRoom, out var members))
        {
            members.TryRemove(connectionId, out _);
            await BroadcastRosterAsync(members, joinedRoom);
        }
    }
});

app.MapGet("/health", () => Results.Ok(new { rooms = rooms.Count }));

app.Run();

static async Task BroadcastRawAsync(
    ConcurrentDictionary<Guid, (WebSocket Socket, string Name)> members,
    Guid senderId,
    string json)
{
    var bytes = Encoding.UTF8.GetBytes(json);
    foreach (var (id, (socket, _)) in members)
    {
        if (id == senderId || socket.State != WebSocketState.Open)
        {
            continue;
        }

        try
        {
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
        }
        catch (Exception)
        {
            // best effort; a dead peer will get reaped on next receive loop
        }
    }
}

static async Task BroadcastRosterAsync(
    ConcurrentDictionary<Guid, (WebSocket Socket, string Name)> members,
    string room)
{
    var roster = members.Values.Select(v => v.Name).ToList();
    var message = JsonSerializer.Serialize(new
    {
        Type = "RosterUpdate",
        Room = room,
        Roster = roster,
    });
    var bytes = Encoding.UTF8.GetBytes(message);

    foreach (var (_, (socket, _)) in members)
    {
        if (socket.State != WebSocketState.Open)
        {
            continue;
        }

        try
        {
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
        }
        catch (Exception)
        {
            // best effort
        }
    }
}
