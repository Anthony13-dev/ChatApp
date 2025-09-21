//var builder = WebApplication.CreateBuilder(args);
//var app = builder.Build();

//app.MapGet("/", () => "Hello World!");

//app.Run();

class Message
{
    public int Id { get; set; }
    public int FromUserId { get; set; }
    public int ToUserId { get; set; }
    public string Body { get; set; } = "";
    public DateTimeOffset SentAt { get; set; } = DateTimeOffset.UtcNow;
    public bool Delivered { get; set; } = false;
    public DateTimeOffset? DeliveredAt { get; set; }
    public string? StreamEntryId { get; set; } // Redis Streams entry id for XACK
}
