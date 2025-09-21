//var builder = WebApplication.CreateBuilder(args);
//var app = builder.Build();

//app.MapGet("/", () => "Hello World!");

//app.Run();

using StackExchange.Redis;
// ===== Redis presence helper =====

class PresenceRedis
{
    private readonly IConnectionMultiplexer _redis;
    public PresenceRedis(IConnectionMultiplexer r) { _redis = r; }
    public async Task OnOpenAsync(string connId, int userId)
    {
        var db = _redis.GetDatabase();
        await db.StringSetAsync($"presence:session:{connId}", userId.ToString(), TimeSpan.FromSeconds(90));
        await db.SetAddAsync($"presence:user:{userId}", connId);
    }
    public async Task OnBeatAsync(string connId)
    {
        var db = _redis.GetDatabase();
        await db.KeyExpireAsync($"presence:session:{connId}", TimeSpan.FromSeconds(90));
    }
    public async Task OnCloseAsync(string connId, int userId)
    {
        var db = _redis.GetDatabase();
        await db.KeyDeleteAsync($"presence:session:{connId}");
        await db.SetRemoveAsync($"presence:user:{userId}", connId);
        await db.StringSetAsync($"presence:last_seen:{userId}", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }
    public async Task<long> CountConnections(int userId)
    {
        var db = _redis.GetDatabase();
        return await db.SetLengthAsync($"presence:user:{userId}");
    }
}
