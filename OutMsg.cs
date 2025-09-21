//var builder = WebApplication.CreateBuilder(args);
//var app = builder.Build();

//app.MapGet("/", () => "Hello World!");

//app.Run();

class OutMsg
{
    public int Id { get; init; }
    public int FromUserId { get; init; }
    public int ToUserId { get; init; }
    public string Body { get; init; }
    public DateTimeOffset SentAt { get; init; }
    public string? StreamId { get; init; }
    public OutMsg(Message m) { Id = m.Id; FromUserId = m.FromUserId; ToUserId = m.ToUserId; Body = m.Body; SentAt = m.SentAt; StreamId = m.StreamEntryId; }
}
