using System.Text.Json;
using LocalAI.Core.Conversation;
using LocalAI.Core.Models;
using LocalAI.Core.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace LocalAI.Storage;

public sealed class SqliteConversationStore : IConversationStore, IDisposable
{
    private const string DefaultTitle = "New conversation";
    private const int MaxTitleLength = 200;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly DbContextOptions<ConversationDbContext> _options;
    private readonly SemaphoreSlim _initializationGate = new(1, 1);
    private bool _initialized;
    private bool _disposed;

    public SqliteConversationStore()
        : this(new SqliteConversationStoreOptions())
    {
    }

    public SqliteConversationStore(string databasePath)
        : this(new SqliteConversationStoreOptions { DatabasePath = databasePath })
    {
    }

    public SqliteConversationStore(SqliteConversationStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.DatabasePath))
        {
            throw new ArgumentException("A SQLite database path is required.", nameof(options));
        }

        DatabasePath = Path.GetFullPath(options.DatabasePath);
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            ForeignKeys = true
        }.ToString();

        _options = new DbContextOptionsBuilder<ConversationDbContext>()
            .UseSqlite(
                connectionString,
                builder => builder.MigrationsAssembly(typeof(ConversationDbContext).Assembly.FullName))
            .Options;
    }

    public string DatabasePath { get; }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (_initialized)
        {
            return;
        }

        await _initializationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            var directory = Path.GetDirectoryName(DatabasePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await using var context = CreateContext();
            await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);

            var recoveredAt = DateTimeOffset.UtcNow;
            await context.Turns
                .Where(turn => turn.CompletedAtUtc == null)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(turn => turn.Outcome, nameof(ConversationTurnOutcome.Interrupted))
                        .SetProperty(turn => turn.CompletedAtUtc, recoveredAt),
                    cancellationToken)
                .ConfigureAwait(false);

            _initialized = true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not ConversationStoreException)
        {
            throw new ConversationStoreException("Conversation storage initialization failed.", ex);
        }
        finally
        {
            _initializationGate.Release();
        }
    }

    public async Task<ConversationRecord> CreateConversationAsync(
        CreateConversationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;
        var entity = new ConversationEntity
        {
            Id = Guid.NewGuid(),
            Title = NormalizeTitle(request.Title ?? DefaultTitle),
            Model = request.Model,
            SystemInstruction = request.SystemInstruction,
            RequestOptionsJson = Serialize(request.RequestOptions),
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        await using var context = CreateContext();
        context.Conversations.Add(entity);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MapConversation(entity);
    }

    public async Task<IReadOnlyList<ConversationSummary>> ListConversationsAsync(
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        await using var context = CreateContext();
        var rows = await context.Conversations
            .AsNoTracking()
            .Select(conversation => new
            {
                conversation.Id,
                conversation.Title,
                conversation.Model,
                conversation.CreatedAtUtc,
                conversation.UpdatedAtUtc,
                TurnCount = conversation.Turns.Count
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows
            .OrderByDescending(row => row.UpdatedAtUtc)
            .ThenBy(row => row.Id)
            .Select(row => new ConversationSummary
            {
                Id = row.Id,
                Title = row.Title,
                Model = row.Model,
                CreatedAtUtc = row.CreatedAtUtc,
                UpdatedAtUtc = row.UpdatedAtUtc,
                TurnCount = row.TurnCount
            })
            .ToArray();
    }

    public async Task<ConversationRecord> GetConversationAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        await using var context = CreateContext();
        var conversation = await context.Conversations
            .AsNoTracking()
            .Include(item => item.Turns)
            .SingleOrDefaultAsync(item => item.Id == conversationId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ConversationNotFoundException($"Conversation '{conversationId}' was not found.");

        return MapConversation(conversation);
    }

    public async Task<ConversationRecord> RenameConversationAsync(
        Guid conversationId,
        string title,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        await using var context = CreateContext();
        var conversation = await context.Conversations
            .Include(item => item.Turns)
            .SingleOrDefaultAsync(item => item.Id == conversationId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ConversationNotFoundException($"Conversation '{conversationId}' was not found.");

        conversation.Title = NormalizeTitle(title);
        conversation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MapConversation(conversation);
    }

    public async Task DeleteConversationAsync(Guid conversationId, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        await using var context = CreateContext();
        var conversation = await context.Conversations
            .Include(item => item.Turns)
            .SingleOrDefaultAsync(item => item.Id == conversationId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ConversationNotFoundException($"Conversation '{conversationId}' was not found.");

        context.Conversations.Remove(conversation);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<ConversationRecord> ResetConversationAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        await using var context = CreateContext();
        var conversation = await context.Conversations
            .Include(item => item.Turns)
            .SingleOrDefaultAsync(item => item.Id == conversationId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ConversationNotFoundException($"Conversation '{conversationId}' was not found.");

        context.Turns.RemoveRange(conversation.Turns);
        conversation.Turns.Clear();
        conversation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MapConversation(conversation);
    }

    public async Task<ConversationTurnRecord> BeginTurnAsync(
        Guid conversationId,
        string userMessage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userMessage);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        await using var context = CreateContext();
        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var conversation = await context.Conversations
            .SingleOrDefaultAsync(item => item.Id == conversationId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ConversationNotFoundException($"Conversation '{conversationId}' was not found.");

        var hasActiveTurn = await context.Turns
            .AnyAsync(
                turn => turn.ConversationId == conversationId && turn.CompletedAtUtc == null,
                cancellationToken)
            .ConfigureAwait(false);
        if (hasActiveTurn)
        {
            throw new ConversationConflictException("The conversation already has an active turn.");
        }

        var lastSequence = await context.Turns
            .Where(turn => turn.ConversationId == conversationId)
            .Select(turn => (int?)turn.Sequence)
            .MaxAsync(cancellationToken)
            .ConfigureAwait(false) ?? 0;

        var now = DateTimeOffset.UtcNow;
        var entity = new ConversationTurnEntity
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            Sequence = lastSequence + 1,
            UserMessage = userMessage,
            CreatedAtUtc = now
        };

        context.Turns.Add(entity);
        conversation.UpdatedAtUtc = now;

        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex)
        {
            throw new ConversationConflictException("The conversation turn could not be started.", ex);
        }

        return MapTurn(entity);
    }

    public async Task<ConversationTurnRecord> FinalizeTurnAsync(
        Guid conversationId,
        Guid turnId,
        ConversationTurnResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        await using var context = CreateContext();
        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var turn = await context.Turns
            .SingleOrDefaultAsync(
                item => item.Id == turnId && item.ConversationId == conversationId,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ConversationNotFoundException($"Turn '{turnId}' was not found in conversation '{conversationId}'.");

        if (turn.CompletedAtUtc is not null)
        {
            throw new ConversationConflictException($"Turn '{turnId}' has already been finalized.");
        }

        if (result.Outcome == ConversationTurnOutcome.Completed && result.CommittedAssistantMessage is null)
        {
            throw new ConversationConflictException("A completed turn requires a committed assistant message.");
        }

        var conversation = await context.Conversations
            .SingleAsync(item => item.Id == conversationId, cancellationToken)
            .ConfigureAwait(false);

        var completedAt = DateTimeOffset.UtcNow;
        turn.Outcome = result.Outcome.ToString();
        turn.AssistantMessage = result.Outcome == ConversationTurnOutcome.Completed
            ? result.CommittedAssistantMessage?.Content
            : null;
        turn.PartialContent = result.PartialContent;
        turn.PartialReasoning = result.PartialReasoning;
        turn.Model = result.Model;
        turn.CompletionStatus = result.CompletionStatus?.ToString();
        turn.FinishReason = result.FinishReason;
        turn.UsageJson = Serialize(result.Usage);
        turn.TimingJson = Serialize(result.Timing);
        turn.ClientMetricsJson = Serialize(result.ClientMetrics);
        turn.ErrorCategory = result.ErrorCategory?.ToString();
        turn.ErrorMessage = result.ErrorMessage;
        turn.CompletedAtUtc = completedAt;
        conversation.UpdatedAtUtc = completedAt;

        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex)
        {
            throw new ConversationConflictException("The conversation turn could not be finalized.", ex);
        }

        return MapTurn(turn);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _initializationGate.Dispose();
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
    }

    private ConversationDbContext CreateContext() => new(_options);

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private static string NormalizeTitle(string title)
    {
        var normalized = title.Trim();
        if (normalized.Length == 0)
        {
            return DefaultTitle;
        }

        if (normalized.Length > MaxTitleLength)
        {
            throw new ArgumentException($"Conversation title cannot exceed {MaxTitleLength} characters.", nameof(title));
        }

        return normalized;
    }

    private static ConversationRecord MapConversation(ConversationEntity conversation)
    {
        return new ConversationRecord
        {
            Id = conversation.Id,
            Title = conversation.Title,
            Model = conversation.Model,
            SystemInstruction = conversation.SystemInstruction,
            RequestOptions = Deserialize<ChatRequestOptions>(conversation.RequestOptionsJson),
            CreatedAtUtc = conversation.CreatedAtUtc,
            UpdatedAtUtc = conversation.UpdatedAtUtc,
            Turns = conversation.Turns
                .OrderBy(turn => turn.Sequence)
                .Select(MapTurn)
                .ToArray()
        };
    }

    private static ConversationTurnRecord MapTurn(ConversationTurnEntity turn)
    {
        return new ConversationTurnRecord
        {
            Id = turn.Id,
            ConversationId = turn.ConversationId,
            Sequence = turn.Sequence,
            UserMessage = turn.UserMessage,
            Outcome = ParseEnum<ConversationTurnOutcome>(turn.Outcome),
            AssistantMessage = turn.AssistantMessage,
            PartialContent = turn.PartialContent,
            PartialReasoning = turn.PartialReasoning,
            Model = turn.Model,
            CompletionStatus = ParseEnum<ChatCompletionStatus>(turn.CompletionStatus),
            FinishReason = turn.FinishReason,
            Usage = Deserialize<UsageMetrics>(turn.UsageJson),
            Timing = Deserialize<TimingMetrics>(turn.TimingJson),
            ClientMetrics = Deserialize<ConversationClientMetrics>(turn.ClientMetricsJson),
            ErrorCategory = ParseEnum<AiProviderErrorCategory>(turn.ErrorCategory),
            ErrorMessage = turn.ErrorMessage,
            CreatedAtUtc = turn.CreatedAtUtc,
            CompletedAtUtc = turn.CompletedAtUtc
        };
    }

    private static TEnum? ParseEnum<TEnum>(string? value)
        where TEnum : struct, Enum
    {
        return Enum.TryParse<TEnum>(value, ignoreCase: true, out var parsed) ? parsed : null;
    }

    private static string? Serialize<T>(T? value)
    {
        return value is null ? null : JsonSerializer.Serialize(value, JsonOptions);
    }

    private static T? Deserialize<T>(string? json)
    {
        return string.IsNullOrWhiteSpace(json)
            ? default
            : JsonSerializer.Deserialize<T>(json, JsonOptions);
    }
}
