using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LocalAI.Storage;

public sealed class ConversationDbContextFactory : IDesignTimeDbContextFactory<ConversationDbContext>
{
    public ConversationDbContext CreateDbContext(string[] args)
    {
        var databasePath = Path.Combine(Path.GetTempPath(), "localai-design", "conversations.db");
        var options = new DbContextOptionsBuilder<ConversationDbContext>()
            .UseSqlite($"Data Source={databasePath}")
            .Options;
        return new ConversationDbContext(options);
    }
}
