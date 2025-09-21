//var builder = WebApplication.CreateBuilder(args);
//var app = builder.Build();

//app.MapGet("/", () => "Hello World!");

//app.Run();

using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using StackExchange.Redis;
// ===== Hub =====
class ChatHub : Hub
{
    private readonly ChatDb _db;
    private readonly IConnectionMultiplexer _redis;
    private readonly PresenceRedis _presence;

    public ChatHub(ChatDb db, 
        IConnectionMultiplexer redis, 
        PresenceRedis presence)
    { 
        _db = db; 
        _redis = redis; 
        _presence = presence; 
    }

    public override async Task OnConnectedAsync()
    {
        if (!int.TryParse(Context.User?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) { Context.Abort(); return; }


        await _presence.OnOpenAsync(Context.ConnectionId, userId);
        await Groups.AddToGroupAsync(Context.ConnectionId, $"user:{userId}");
        await Clients.Group($"user:{userId}").SendAsync("presence", new { userId, onlineConnections = await _presence.CountConnections(userId) });


        // Start mailbox delivery loop for this user
        _ = Task.Run(() => DeliveryLoop(userId, Context.ConnectionAborted), Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? ex)
    {
        if (int.TryParse(Context.User?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            await _presence.OnCloseAsync(Context.ConnectionId, userId);
            await Clients.Group($"user:{userId}").SendAsync("presence", new { userId, onlineConnections = await _presence.CountConnections(userId) });
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"user:{userId}");
        }
        await base.OnDisconnectedAsync(ex);
    }

    // Send a DM. Always persist to DB; add to recipient's Redis Stream; live-push if online.
    public async Task<int> SendDirect(int toUserId, string text)
    {
        if (!int.TryParse(Context.User?.FindFirstValue(ClaimTypes.NameIdentifier), out var fromUserId))
            throw new HubException("unauthorized");



        var msg = new Message { FromUserId = fromUserId, ToUserId = toUserId, Body = text, SentAt = DateTimeOffset.UtcNow };
        _db.Messages.Add(msg);
        await _db.SaveChangesAsync();


        // Add to mailbox stream for recipient
        var rdb = _redis.GetDatabase();
        var streamKey = $"mb:{toUserId}";
        await EnsureConsumerGroup(rdb, streamKey, "cg");
        var fields = new NameValueEntry[] {
                    new("id", msg.Id.ToString()),
                    new("from", fromUserId.ToString()),
                    new("to", toUserId.ToString()),
                    new("body", msg.Body),
                    new("ts", msg.SentAt.ToUnixTimeMilliseconds().ToString())
                };
        var entryId = await rdb.StreamAddAsync(streamKey, fields, maxLength: null, useApproximateMaxLength: false);
        msg.StreamEntryId = entryId;
        await _db.SaveChangesAsync();

        var payload = new OutMsg(msg);

        //// Try live deliver to online connections
        //await Clients.Group($"user:{toUserId}").SendAsync("message", new OutMsg(msg));
        //return msg.Id;

        // Deliver to both parties
        await Clients.Users(new[] { fromUserId.ToString(), toUserId.ToString() })
                     .SendAsync("message", payload);

        return msg.Id;
    }

    private async Task DeliveryLoop(int userId, CancellationToken ct)
    {
        var db = _redis.GetDatabase();
        var streamKey = $"mb:{userId}";
        var group = "cg";
        var consumer = $"{Environment.MachineName}:{Context.ConnectionId}";


        await EnsureConsumerGroup(db, streamKey, group);


        // 1) Drain PENDING first (deliveries assigned but not acked)
        while (!ct.IsCancellationRequested)
        {
            var pending = await db.StreamReadGroupAsync(streamKey, group, consumer, "0-0", count: 100);
            if (pending.Length == 0) break;
            foreach (var e in pending)
                await SendEntryToCaller(db, e);
        }


        // 2) Read new messages continuously (simple poll; for production use BLOCK)
        while (!ct.IsCancellationRequested)
        {
            var entries = await db.StreamReadGroupAsync(streamKey, group, consumer, ">", count: 100);
            foreach (var e in entries)
                await SendEntryToCaller(db, e);
            await Task.Delay(1000, ct);
        }
    }

    private async Task SendEntryToCaller(IDatabase db, StreamEntry e)
    {
        var dict = e.Values.ToDictionary(v => v.Name, v => v.Value);
        var id = int.Parse(dict["id"]);
        var from = int.Parse(dict["from"]);
        var to = int.Parse(dict["to"]);
        var body = (string)dict["body"];
        var ts = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(dict["ts"]));


        // ensure DB row exists (for older messages sent before streamId persisted)
        var msg = await _db.Messages.FindAsync(id);
        if (msg == null)
        {
            msg = new Message { Id = id, FromUserId = from, ToUserId = to, Body = body, SentAt = ts, StreamEntryId = e.Id };
            _db.Messages.Add(msg);
            await _db.SaveChangesAsync();
        }
        else if (string.IsNullOrEmpty(msg.StreamEntryId))
        {
            msg.StreamEntryId = e.Id;
            await _db.SaveChangesAsync();
        }


        await Clients.Caller.SendAsync("message", new OutMsg(msg));
    }

    private static async Task EnsureConsumerGroup(IDatabase db, string streamKey, string group)
    {
        try { await db.StreamCreateConsumerGroupAsync(streamKey, group, position: "$", createStream: true); }
        catch (RedisServerException ex) when (ex.Message.Contains("BUSYGROUP")) { /* already exists */ }
    }

}