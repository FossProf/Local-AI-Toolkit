using Microsoft.EntityFrameworkCore;

namespace LocalAI.Storage;

public sealed class ConversationDbContext : DbContext
{
    public ConversationDbContext(DbContextOptions<ConversationDbContext> options)
        : base(options)
    {
    }

    internal DbSet<ConversationEntity> Conversations => Set<ConversationEntity>();
    internal DbSet<ConversationTurnEntity> Turns => Set<ConversationTurnEntity>();
    internal DbSet<ToolAuditEntity> ToolAuditEvents => Set<ToolAuditEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ToolAuditEntity>(entity =>
        {
            entity.ToTable("ToolAuditEvents");
            entity.HasKey(item => item.Sequence);
            entity.Property(item => item.ToolId).IsRequired();
            entity.HasIndex(item => item.RecordId).IsUnique();
            entity.HasIndex(item => new { item.AttemptId, item.Kind }).IsUnique();
            entity.HasIndex(item => item.AttemptId).IsUnique().HasFilter("\"Kind\" <> 0");
            entity.HasIndex(item => new { item.ExecutionId, item.Sequence });
            entity.HasIndex(item => new { item.ToolId, item.Sequence });
            entity.HasIndex(item => new { item.RegistryId, item.RegistrationId, item.Sequence });
            entity.HasIndex(item => new { item.FinalStatus, item.Sequence });
            entity.HasIndex(item => item.EventUtcTicks);
        });

        modelBuilder.Entity<ConversationEntity>(entity =>
        {
            entity.ToTable("Conversations");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Title).IsRequired();
            entity.Property(item => item.Model);
            entity.Property(item => item.SystemInstruction);
            entity.Property(item => item.RequestOptionsJson);
            entity.Property(item => item.CreatedAtUtc).IsRequired();
            entity.Property(item => item.UpdatedAtUtc).IsRequired();
            entity.Property(item => item.Revision).IsRequired();
            entity.Property(item => item.ProfileId);
            entity.Property(item => item.ProfileRevision);
            entity
                .HasMany(item => item.Turns)
                .WithOne(item => item.Conversation)
                .HasForeignKey(item => item.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AiProfileEntity>(entity =>
        {
            entity.ToTable("AiProfiles");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Name).IsRequired();
            entity.Property(item => item.OptionsJson).IsRequired();
            entity.Property(item => item.CreatedAtUtc).IsRequired();
            entity.Property(item => item.UpdatedAtUtc).IsRequired();
            entity.Property(item => item.Revision).IsRequired();
            entity.Property(item => item.IsDefault).IsRequired();
            entity.HasIndex(item => item.IsDefault).IsUnique().HasFilter("\"IsDefault\" = 1");
        });

        modelBuilder.Entity<ConversationTurnEntity>(entity =>
        {
            entity.ToTable("Turns");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.ConversationId).IsRequired();
            entity.Property(item => item.Sequence).IsRequired();
            entity.Property(item => item.UserMessage).IsRequired();
            entity.Property(item => item.Outcome);
            entity.Property(item => item.AssistantMessage);
            entity.Property(item => item.PartialContent);
            entity.Property(item => item.PartialReasoning);
            entity.Property(item => item.Model);
            entity.Property(item => item.CompletionStatus);
            entity.Property(item => item.FinishReason);
            entity.Property(item => item.UsageJson);
            entity.Property(item => item.TimingJson);
            entity.Property(item => item.ClientMetricsJson);
            entity.Property(item => item.ErrorCategory);
            entity.Property(item => item.ErrorMessage);
            entity.Property(item => item.CreatedAtUtc).IsRequired();
            entity.Property(item => item.CompletedAtUtc);
            entity.HasIndex(item => new { item.ConversationId, item.Sequence }).IsUnique();
            entity
                .HasIndex(item => new { item.ConversationId, item.CompletedAtUtc })
                .IsUnique()
                .HasFilter("\"CompletedAtUtc\" IS NULL");
        });
    }
}

internal sealed class ConversationEntity
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Model { get; set; }
    public string? SystemInstruction { get; set; }
    public string? RequestOptionsJson { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public long Revision { get; set; }
    public Guid? ProfileId { get; set; }
    public long? ProfileRevision { get; set; }
    public List<ConversationTurnEntity> Turns { get; set; } = [];
}

internal sealed class AiProfileEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? SystemInstruction { get; set; }
    public string? Model { get; set; }
    public string OptionsJson { get; set; } = "{}";
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public long Revision { get; set; }
    public bool IsDefault { get; set; }
}

internal sealed class ConversationTurnEntity
{
    public Guid Id { get; set; }
    public Guid ConversationId { get; set; }
    public int Sequence { get; set; }
    public string UserMessage { get; set; } = string.Empty;
    public string? Outcome { get; set; }
    public string? AssistantMessage { get; set; }
    public string? PartialContent { get; set; }
    public string? PartialReasoning { get; set; }
    public string? Model { get; set; }
    public string? CompletionStatus { get; set; }
    public string? FinishReason { get; set; }
    public string? UsageJson { get; set; }
    public string? TimingJson { get; set; }
    public string? ClientMetricsJson { get; set; }
    public string? ErrorCategory { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public ConversationEntity? Conversation { get; set; }
}
