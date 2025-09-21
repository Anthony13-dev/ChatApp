//var builder = WebApplication.CreateBuilder(args);
//var app = builder.Build();

//app.MapGet("/", () => "Hello World!");

//app.Run();

using BCrypt.Net;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using StackExchange.Redis;
using System.Net.NetworkInformation;
using System.Security.Claims;
using System.Text;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<ChatDb>(o => o.UseSqlite("Data Source=chat.db"));

// ===== Redis =====
var redisConn = builder.Configuration["REDIS__CONNECTION"] ?? builder.Configuration["REDIS"] ?? "localhost:6379";
var mux = await ConnectionMultiplexer.ConnectAsync(redisConn);
builder.Services.AddSingleton<IConnectionMultiplexer>(mux);

// ===== CORS for Blazor dev =====
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
p.SetIsOriginAllowed(_ => true).AllowAnyHeader().AllowAnyMethod().AllowCredentials()
));

// ===== JWT Auth =====
var jwtKey = builder.Configuration["JWT_KEY"] ?? "dev-only-32char-min-secret-key-please-change";
var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));


builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
.AddJwtBearer(o =>
{
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = false,
        ValidateAudience = false,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = signingKey,
        ClockSkew = TimeSpan.FromSeconds(5),
        NameClaimType = ClaimTypes.NameIdentifier
    };
    o.Events = new JwtBearerEvents
    {
        OnMessageReceived = ctx =>
        {
            var accessToken = ctx.Request.Query["access_token"];
            var path = ctx.HttpContext.Request.Path;
            if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/ws"))
                ctx.Token = accessToken;
            return Task.CompletedTask;
        }
    };
});

builder.Services.AddAuthorization();
builder.Services.AddSignalR();

// Backplane optional (uncomment if running multiple pods and have Redis backplane package)
// builder.Services.AddSignalR().AddStackExchangeRedis(redisConn);


// Presence service now just a thin helper over Redis
builder.Services.AddSingleton<PresenceRedis>();

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ChatDb>();
    await db.Database.EnsureCreatedAsync(); // <— creates Users/Messages if missing
}

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ChatDb>();
    await db.Database.MigrateAsync();
}


app.UseDefaultFiles();
app.UseStaticFiles();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();

// ===== Auth endpoints =====
app.MapPost("/auth/register", async (ChatDb db, RegisterDto dto) =>
{
    if (string.IsNullOrWhiteSpace(dto.Username) || string.IsNullOrWhiteSpace(dto.Password))
        return Results.BadRequest("username/password required");


    if (await db.Users.AnyAsync(u => u.Username == dto.Username))
        return Results.Conflict("username taken");


    var user = new User
    {
        Username = dto.Username,
        PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password)
    };
    db.Users.Add(user);
    await db.SaveChangesAsync();
    return Results.Ok(new { user.Id, user.Username });
});


app.MapPost("/auth/login", async (ChatDb db, LoginDto dto) =>
{
    var user = await db.Users.SingleOrDefaultAsync(u => u.Username == dto.Username);
    if (user is null || !BCrypt.Net.BCrypt.Verify(dto.Password, user.PasswordHash))
        return Results.Unauthorized();


    var token = JwtHelper.IssueJwt(user.Id.ToString(), dto.Username, signingKey);
    return Results.Ok(new { token, user = new { user.Id, user.Username } });
});

// ===== Backlog fetch (DB as source of truth for demo) =====
app.MapGet("/messages/backlog", async (ChatDb db, ClaimsPrincipal me) =>
{
    var uid = me.FindFirstValue(ClaimTypes.NameIdentifier);
    if (uid is null) return Results.Unauthorized();
    var myId = int.Parse(uid);


    //var msgs = await db.Messages
    //.Where(m => m.ToUserId == myId && !m.Delivered)
    //.OrderBy(m => m.SentAt)
    //.Take(200)
    //.Select(m => new OutMsg(m))
    //.ToListAsync();


    //return Results.Ok(msgs);

    // /messages/backlog
    var msgs = await db.Messages
        .Where(m => m.ToUserId == myId && !m.Delivered)
        .OrderBy(m => m.Id)         // use Id instead of SentAt
        .Take(200)
        .Select(m => new OutMsg(m))
        .ToListAsync();
    return Results.Ok(msgs);

}).RequireAuthorization();


// ACK: marks DB and XACKs Redis stream using stored stream id
app.MapPost("/messages/ack", async (ChatDb db, IConnectionMultiplexer redis, ClaimsPrincipal me, AckDto dto) =>
{
    var uid = me.FindFirstValue(ClaimTypes.NameIdentifier);
    if (uid is null) return Results.Unauthorized();
    var myId = int.Parse(uid);


    var msg = await db.Messages.SingleOrDefaultAsync(m => m.Id == dto.MessageId && m.ToUserId == myId);
    if (msg is null) return Results.NotFound();


    if (!msg.Delivered)
    {
        msg.Delivered = true;
        msg.DeliveredAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
    }


    if (!string.IsNullOrEmpty(msg.StreamEntryId))
    {
        var streamKey = $"mb:{myId}";
        var rdb = redis.GetDatabase();
        await rdb.StreamAcknowledgeAsync(streamKey, "cg", msg.StreamEntryId);
        // Optional hard delete to shrink stream (demo):
        await rdb.StreamDeleteAsync(streamKey, new RedisValue[] { msg.StreamEntryId });
    }


    return Results.Ok();
}).RequireAuthorization();

app.MapGet("/presence/me", async (PresenceRedis ps, ClaimsPrincipal me) =>
{
    var uid = me.FindFirstValue(ClaimTypes.NameIdentifier);
    return uid is null ? Results.Unauthorized() : Results.Ok(new { onlineConnections = await ps.CountConnections(int.Parse(uid)) });
}).RequireAuthorization();

app.MapGet("/users", async (ChatDb db) =>
    await db.Users.Select(u => new { u.Id, u.Username }).OrderBy(u => u.Id).ToListAsync());



app.MapHub<ChatHub>("/ws").RequireAuthorization();


app.Run();