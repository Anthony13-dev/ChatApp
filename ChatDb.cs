
//var builder = WebApplication.CreateBuilder(args);
//var app = builder.Build();

//app.MapGet("/", () => "Hello World!");

//app.Run();

using Microsoft.EntityFrameworkCore;
// ===== Db + Models =====
class ChatDb : DbContext
{
    public ChatDb(DbContextOptions<ChatDb> o) : base(o) { }
    public DbSet<User> Users => Set<User>();
    public DbSet<Message> Messages => Set<Message>();
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>().HasIndex(u => u.Username).IsUnique();
        b.Entity<Message>().HasIndex(m => new { m.ToUserId, m.Delivered, m.SentAt });
        b.Entity<Message>().Property(m => m.StreamEntryId).HasMaxLength(64);
    }
}
