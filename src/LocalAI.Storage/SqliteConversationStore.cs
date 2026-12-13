using System.Text.Json;
using LocalAI.Core.Conversation;
using LocalAI.Core.Models;
using LocalAI.Core.Persistence;
using LocalAI.Core.Profiles;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace LocalAI.Storage;

public sealed partial class SqliteConversationStore : IConversationStore, IAiProfileStore, IConversationOwnerRelease, IDisposable
{
    private const string DefaultTitle = "New conversation";
    private const int MaxTitleLength = 200;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly DbContextOptions<ConversationDbContext> _options;
    private readonly SemaphoreSlim _initializationGate = new(1, 1);
    private readonly SemaphoreSlim _mutationGate = new(1, 1);
    private readonly object _lifecycleGate = new();
    private readonly Dictionary<Guid, Guid> _turnOwners = [];
    private FileStream? _ownershipLock;
    private TaskCompletionSource? _operationsDrained;
    private TaskCompletionSource? _disposeCompletion;
    private int _activeOperations;
    private bool _initialized;
    private bool _disposeRequested;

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

    private string OwnershipLockPath => DatabasePath + ".lock";

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        using var operation = EnterOperation();
        await InitializeCoreAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<ConversationRecord> CreateConversationAsync(
        CreateConversationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;
        var entity = new ConversationEntity
        {
            Id = Guid.NewGuid(),
            Title = NormalizeTitle(request.Title ?? DefaultTitle),
            Model = request.Model,
            SystemInstruction = request.SystemInstruction,
            RequestOptionsJson = Serialize(request.RequestOptions),
            ProfileId = request.ProfileId,
            ProfileRevision = request.ProfileRevision,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            Revision = 0
        };

        await using var context = CreateContext();
        context.Conversations.Add(entity);
        await SaveChangesAsync(context, "The conversation could not be created.", cancellationToken)
            .ConfigureAwait(false);
        return MapConversation(entity);
    }

    public async Task<IReadOnlyList<ConversationSummary>> ListConversationsAsync(
        CancellationToken cancellationToken = default)
    {
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        try
        {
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
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            throw new ConversationStoreException("Conversations could not be listed.", ex);
        }
    }

    public async Task<ConversationRecord> GetConversationAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await using var context = CreateContext();
            var conversation = await context.Conversations
                .AsNoTracking()
                .Include(item => item.Turns)
                .SingleOrDefaultAsync(item => item.Id == conversationId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new ConversationNotFoundException($"Conversation '{conversationId}' was not found.");

            return MapConversation(conversation);
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            throw new ConversationStoreException($"Conversation '{conversationId}' could not be read.", ex);
        }
    }

    public async Task<ConversationRecord> RenameConversationAsync(
        Guid conversationId,
        string title,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        await using var context = CreateContext();
        var conversation = await context.Conversations
            .Include(item => item.Turns)
            .SingleOrDefaultAsync(item => item.Id == conversationId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ConversationNotFoundException($"Conversation '{conversationId}' was not found.");

        conversation.Title = NormalizeTitle(title);
        conversation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await SaveChangesAsync(context, "The conversation could not be renamed.", cancellationToken)
            .ConfigureAwait(false);
        return MapConversation(conversation);
    }

    public async Task DeleteConversationAsync(Guid conversationId, CancellationToken cancellationToken = default)
    {
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await DeleteConversationCoreAsync(conversationId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    private async Task DeleteConversationCoreAsync(Guid conversationId, CancellationToken cancellationToken)
    {

        await using var context = CreateContext();
        var conversation = await context.Conversations
            .Include(item => item.Turns)
            .SingleOrDefaultAsync(item => item.Id == conversationId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ConversationNotFoundException($"Conversation '{conversationId}' was not found.");

        if (conversation.Turns.Any(turn => turn.CompletedAtUtc is null))
        {
            throw new ConversationConflictException("Conversations with an active turn cannot be deleted.");
        }

        context.Conversations.Remove(conversation);
        await SaveChangesAsync(context, "The conversation could not be deleted.", cancellationToken)
            .ConfigureAwait(false);
        _turnOwners.Remove(conversationId);
    }

    public async Task<ConversationRecord> ResetConversationAsync(
        Guid conversationId,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ResetConversationCoreAsync(conversationId, expectedRevision, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    private async Task<ConversationRecord> ResetConversationCoreAsync(
        Guid conversationId,
        long expectedRevision,
        CancellationToken cancellationToken)
    {

        await using var context = CreateContext();
        var conversation = await context.Conversations
            .Include(item => item.Turns)
            .SingleOrDefaultAsync(item => item.Id == conversationId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ConversationNotFoundException($"Conversation '{conversationId}' was not found.");

        EnsureRevision(conversation, expectedRevision);
        if (conversation.Turns.Any(turn => turn.CompletedAtUtc is null))
        {
            throw new ConversationConflictException("Conversations with an active turn cannot be reset.");
        }

        context.Turns.RemoveRange(conversation.Turns);
        conversation.Turns.Clear();
        conversation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        conversation.Revision++;
        await SaveChangesAsync(context, "The conversation could not be reset.", cancellationToken)
            .ConfigureAwait(false);
        _turnOwners.Remove(conversationId);
        return MapConversation(conversation);
    }

    public async Task<ConversationRecord> RecoverActiveTurnAsync(
        Guid conversationId,
        long expectedRevision,
        CancellationToken cancellationToken = default,
        Guid? ownerId = null)
    {
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RecoverActiveTurnCoreAsync(conversationId, expectedRevision, cancellationToken, ownerId)
                .ConfigureAwait(false);
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    private async Task<ConversationRecord> RecoverActiveTurnCoreAsync(
        Guid conversationId,
        long expectedRevision,
        CancellationToken cancellationToken,
        Guid? ownerId)
    {

        await using var context = CreateContext();
        var conversation = await context.Conversations
            .Include(item => item.Turns)
            .SingleOrDefaultAsync(item => item.Id == conversationId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ConversationNotFoundException($"Conversation '{conversationId}' was not found.");

        EnsureRevision(conversation, expectedRevision);

        var activeTurn = conversation.Turns.SingleOrDefault(turn => turn.CompletedAtUtc is null);
        if (activeTurn is null)
        {
            _turnOwners.Remove(conversationId);
            return MapConversation(conversation);
        }

        EnsureTurnOwner(conversationId, ownerId);

        var recoveredAt = DateTimeOffset.UtcNow;
        activeTurn.Outcome = nameof(ConversationTurnOutcome.Interrupted);
        activeTurn.CompletedAtUtc = recoveredAt;
        activeTurn.ErrorCategory = null;
        activeTurn.ErrorMessage = "The conversation turn was explicitly recovered.";
        conversation.UpdatedAtUtc = recoveredAt;
        conversation.Revision++;

        await SaveChangesAsync(context, "The active conversation turn could not be recovered.", cancellationToken)
            .ConfigureAwait(false);
        _turnOwners.Remove(conversationId);
        return MapConversation(conversation);
    }

    public async Task<ConversationTurnRecord> BeginTurnAsync(
        Guid conversationId,
        string userMessage,
        long expectedRevision,
        CancellationToken cancellationToken = default,
        Guid? ownerId = null)
    {
        ArgumentNullException.ThrowIfNull(userMessage);
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await BeginTurnCoreAsync(conversationId, userMessage, expectedRevision, cancellationToken, ownerId)
                .ConfigureAwait(false);
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    private async Task<ConversationTurnRecord> BeginTurnCoreAsync(
        Guid conversationId,
        string userMessage,
        long expectedRevision,
        CancellationToken cancellationToken,
        Guid? ownerId)
    {

        await using var context = CreateContext();
        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var conversation = await context.Conversations
            .SingleOrDefaultAsync(item => item.Id == conversationId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ConversationNotFoundException($"Conversation '{conversationId}' was not found.");

        EnsureRevision(conversation, expectedRevision);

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
        conversation.Revision++;

        await SaveAndCommitAsync(
            context,
            transaction,
            "The conversation turn could not be started.",
            cancellationToken).ConfigureAwait(false);
        _turnOwners[conversationId] = ownerId ?? Guid.Empty;
        return MapTurn(entity);
    }

    public async Task<ConversationTurnRecord> FinalizeTurnAsync(
        Guid conversationId,
        Guid turnId,
        long expectedRevision,
        ConversationTurnResult result,
        CancellationToken cancellationToken = default,
        Guid? ownerId = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await FinalizeTurnCoreAsync(
                conversationId, turnId, expectedRevision, result, cancellationToken, ownerId).ConfigureAwait(false);
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    private async Task<ConversationTurnRecord> FinalizeTurnCoreAsync(
        Guid conversationId,
        Guid turnId,
        long expectedRevision,
        ConversationTurnResult result,
        CancellationToken cancellationToken,
        Guid? ownerId)
    {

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

        EnsureTurnOwner(conversationId, ownerId);

        ValidateFinalization(turn, result);

        var conversation = await context.Conversations
            .SingleAsync(item => item.Id == conversationId, cancellationToken)
            .ConfigureAwait(false);
        EnsureRevision(conversation, expectedRevision);

        var completedAt = DateTimeOffset.UtcNow;
        turn.Outcome = result.Outcome.ToString();
        turn.AssistantMessage = result.Outcome == ConversationTurnOutcome.Completed
            ? result.CommittedAssistantMessage!.Content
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
        conversation.Revision++;

        await SaveAndCommitAsync(
            context,
            transaction,
            "The conversation turn could not be finalized.",
            cancellationToken).ConfigureAwait(false);
        _turnOwners.Remove(conversationId);
        return MapTurn(turn);
    }

    public async Task<IReadOnlyList<AiProfile>> ListProfilesAsync(CancellationToken cancellationToken = default)
    {
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var context = CreateContext();
        var profiles = await context.Set<AiProfileEntity>().AsNoTracking()
            .OrderByDescending(item => item.IsDefault).ThenBy(item => item.Name).ThenBy(item => item.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return profiles.Select(MapProfile).ToArray();
    }

    public async Task<AiProfile> GetProfileAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var context = CreateContext();
        var profile = await context.Set<AiProfileEntity>().AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == profileId, cancellationToken).ConfigureAwait(false)
            ?? throw new ConversationNotFoundException($"Profile '{profileId}' was not found.");
        return MapProfile(profile);
    }

    public async Task<AiProfile> GetDefaultProfileAsync(CancellationToken cancellationToken = default)
    {
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var context = CreateContext();
        var profile = await context.Set<AiProfileEntity>().AsNoTracking()
            .SingleOrDefaultAsync(item => item.IsDefault, cancellationToken).ConfigureAwait(false)
            ?? throw new ConversationStoreException("No default AI profile is configured.");
        return MapProfile(profile);
    }

    public async Task<AiProfile> CreateProfileAsync(CreateAiProfileRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        AiProfileResolver.Validate(request.Name, request.SystemInstruction, request.Model, request.Options ?? new ChatRequestOptions());
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var context = CreateContext();
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            if (request.IsDefault)
            {
                await context.Set<AiProfileEntity>().Where(item => item.IsDefault)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.IsDefault, false)
                        .SetProperty(item => item.Revision, item => item.Revision + 1)
                        .SetProperty(item => item.UpdatedAtUtc, DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);
            }
            var now = DateTimeOffset.UtcNow;
            var entity = new AiProfileEntity
            {
                Id = Guid.NewGuid(), Name = request.Name.Trim(), Description = request.Description,
                SystemInstruction = AiProfileResolver.NormalizeInstruction(request.SystemInstruction), Model = AiProfileResolver.NormalizeModel(request.Model),
                OptionsJson = Serialize(request.Options ?? new ChatRequestOptions())!,
                CreatedAtUtc = now, UpdatedAtUtc = now, IsDefault = request.IsDefault
            };
            context.Set<AiProfileEntity>().Add(entity);
            await SaveAndCommitAsync(context, transaction, "The AI profile could not be created.", cancellationToken).ConfigureAwait(false);
            return MapProfile(entity);
        }
        finally { _mutationGate.Release(); }
    }

    public async Task<AiProfile> DuplicateProfileAsync(Guid profileId, string name, CancellationToken cancellationToken = default)
    {
        var source = await GetProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
        return await CreateProfileAsync(new CreateAiProfileRequest
        {
            Name = name,
            Description = source.Description,
            SystemInstruction = source.SystemInstruction,
            Model = source.Model,
            Options = source.Options,
            IsDefault = false
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> ExportProfilesAsync(CancellationToken cancellationToken = default)
    {
        return AiProfileJson.Export(await ListProfilesAsync(cancellationToken).ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<AiProfile>> ImportProfilesAsync(string json, AiProfileImportOptions? options = null, CancellationToken cancellationToken = default)
    {
        var profiles = AiProfileJson.Import(json);
        options ??= new AiProfileImportOptions();
        if (options.ImportAsCopy)
        {
            var now = DateTimeOffset.UtcNow;
            profiles = profiles.Select(profile => profile with { Id = Guid.NewGuid(), Revision = 0, CreatedAtUtc = now, UpdatedAtUtc = now, IsDefault = false }).ToArray();
        }
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var context = CreateContext();
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var ids = profiles.Select(profile => profile.Id).ToArray();
            if (await context.Set<AiProfileEntity>().AnyAsync(profile => ids.Contains(profile.Id), cancellationToken).ConfigureAwait(false))
            {
                throw new ConversationConflictException("Profile import would overwrite an existing profile.");
            }
            if (profiles.Any(profile => profile.IsDefault) && !options.AllowDefaultChange)
            {
                throw new ConversationConflictException("Import would change the default profile; opt in explicitly.");
            }
            if (profiles.Any(profile => profile.IsDefault))
            {
                await context.Set<AiProfileEntity>().Where(item => item.IsDefault)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.IsDefault, false)
                        .SetProperty(item => item.Revision, item => item.Revision + 1)
                        .SetProperty(item => item.UpdatedAtUtc, DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);
            }
            foreach (var profile in profiles)
            {
                context.Set<AiProfileEntity>().Add(new AiProfileEntity
                {
                    Id = profile.Id, Name = profile.Name.Trim(), Description = profile.Description,
                    SystemInstruction = AiProfileResolver.NormalizeInstruction(profile.SystemInstruction), Model = AiProfileResolver.NormalizeModel(profile.Model),
                    OptionsJson = Serialize(profile.Options)!, CreatedAtUtc = profile.CreatedAtUtc,
                    UpdatedAtUtc = profile.UpdatedAtUtc, Revision = profile.Revision, IsDefault = profile.IsDefault
                });
            }
            await SaveAndCommitAsync(context, transaction, "The AI profile import could not be committed.", cancellationToken).ConfigureAwait(false);
            var importedIds = profiles.Select(profile => profile.Id).ToArray();
            try
            {
                var persisted = await context.Set<AiProfileEntity>().AsNoTracking()
                    .Where(profile => importedIds.Contains(profile.Id)).ToListAsync(CancellationToken.None).ConfigureAwait(false);
                return persisted.Select(MapProfile).ToArray();
            }
            catch (Exception ex) when (ex is not ConversationStoreException)
            {
                throw new ConversationStoreException(
                    "The AI profile import was committed, but the normalized records could not be read back.", ex);
            }
        }
        finally { _mutationGate.Release(); }
    }

    public Task<IReadOnlyList<AiProfile>> ImportProfilesAsync(string json, CancellationToken cancellationToken) =>
        ImportProfilesAsync(json, options: null, cancellationToken);

    public async Task<AiProfile> UpdateProfileAsync(Guid profileId, long expectedRevision, UpdateAiProfileRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        AiProfileResolver.Validate(request.Name, request.SystemInstruction, request.Model, request.Options ?? new ChatRequestOptions());
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var context = CreateContext();
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var entity = await context.Set<AiProfileEntity>().SingleOrDefaultAsync(item => item.Id == profileId, cancellationToken).ConfigureAwait(false)
                ?? throw new ConversationNotFoundException($"Profile '{profileId}' was not found.");
            if (entity.Revision != expectedRevision) throw new ConversationConflictException($"Profile '{profileId}' revision is stale.");
            if (entity.IsDefault && !request.IsDefault) throw new ConversationConflictException("The default profile must be replaced before it can be unset.");
            if (request.IsDefault)
            {
                await context.Set<AiProfileEntity>().Where(item => item.IsDefault && item.Id != profileId)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.IsDefault, false)
                        .SetProperty(item => item.Revision, item => item.Revision + 1)
                        .SetProperty(item => item.UpdatedAtUtc, DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);
            }
            entity.Name = request.Name.Trim(); entity.Description = request.Description; entity.SystemInstruction = AiProfileResolver.NormalizeInstruction(request.SystemInstruction);
            entity.Model = AiProfileResolver.NormalizeModel(request.Model); entity.OptionsJson = Serialize(request.Options ?? new ChatRequestOptions())!;
            entity.IsDefault = request.IsDefault; entity.UpdatedAtUtc = DateTimeOffset.UtcNow; entity.Revision++;
            await SaveAndCommitAsync(context, transaction, "The AI profile could not be updated.", cancellationToken).ConfigureAwait(false);
            return MapProfile(entity);
        }
        finally { _mutationGate.Release(); }
    }

    public async Task SetDefaultProfileAsync(Guid profileId, long expectedRevision, CancellationToken cancellationToken = default)
    {
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var context = CreateContext();
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var target = await context.Set<AiProfileEntity>().SingleOrDefaultAsync(item => item.Id == profileId, cancellationToken).ConfigureAwait(false)
                ?? throw new ConversationNotFoundException($"Profile '{profileId}' was not found.");
            if (target.Revision != expectedRevision) throw new ConversationConflictException($"Profile '{profileId}' revision is stale.");
            await context.Set<AiProfileEntity>().Where(item => item.IsDefault && item.Id != profileId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.IsDefault, false)
                    .SetProperty(item => item.Revision, item => item.Revision + 1)
                    .SetProperty(item => item.UpdatedAtUtc, DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);
            target.IsDefault = true; target.Revision++; target.UpdatedAtUtc = DateTimeOffset.UtcNow;
            await SaveAndCommitAsync(context, transaction, "The default AI profile could not be changed.", cancellationToken).ConfigureAwait(false);
        }
        finally { _mutationGate.Release(); }
    }

    public async Task DeleteProfileAsync(Guid profileId, long expectedRevision, CancellationToken cancellationToken = default)
    {
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var context = CreateContext();
            var entity = await context.Set<AiProfileEntity>().SingleOrDefaultAsync(item => item.Id == profileId, cancellationToken).ConfigureAwait(false)
                ?? throw new ConversationNotFoundException($"Profile '{profileId}' was not found.");
            if (entity.Revision != expectedRevision) throw new ConversationConflictException($"Profile '{profileId}' revision is stale.");
            if (entity.IsDefault) throw new ConversationConflictException("The default profile cannot be deleted; select another default first.");
            context.Set<AiProfileEntity>().Remove(entity);
            await SaveChangesAsync(context, "The AI profile could not be deleted.", cancellationToken).ConfigureAwait(false);
        }
        finally { _mutationGate.Release(); }
    }

    public void Dispose()
    {
        Task? drainTask = null;
        Task? disposeTask = null;
        var isOwner = false;

        lock (_lifecycleGate)
        {
            if (!_disposeRequested)
            {
                _disposeRequested = true;
                isOwner = true;
                _disposeCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                if (_activeOperations > 0)
                {
                    _operationsDrained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    drainTask = _operationsDrained.Task;
                }
            }
            else
            {
                disposeTask = _disposeCompletion?.Task;
            }
        }

        if (!isOwner)
        {
            disposeTask?.GetAwaiter().GetResult();
            return;
        }

        drainTask?.GetAwaiter().GetResult();

        ReleaseOwnership();
        _initializationGate.Dispose();
        _mutationGate.Dispose();
        _disposeCompletion!.TrySetResult();
    }

    private async Task InitializeCoreAsync(CancellationToken cancellationToken)
    {
        if (_initialized)
        {
            return;
        }

        await _initializationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var ownershipAcquired = false;
        var initialized = false;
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

            AcquireOwnership();
            ownershipAcquired = true;

            await using var context = CreateContext();
            await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            await EnsureGenericProfileAsync(context, cancellationToken).ConfigureAwait(false);
            await RecoverAbandonedTurnsAsync(context, cancellationToken).ConfigureAwait(false);
            await RecoverAbandonedToolAttemptsAsync(context, cancellationToken).ConfigureAwait(false);
            _initialized = true;
            initialized = true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ConversationStoreException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ConversationStoreException("Conversation storage initialization failed.", ex);
        }
        finally
        {
            if (ownershipAcquired && !initialized)
            {
                ReleaseOwnership();
            }

            _initializationGate.Release();
        }
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (_initialized)
        {
            return;
        }

        await InitializeCoreAsync(cancellationToken).ConfigureAwait(false);
    }

    private void AcquireOwnership()
    {
        try
        {
            _ownershipLock = new FileStream(
                OwnershipLockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
        }
        catch (IOException ex)
        {
            throw new ConversationOwnershipException(
                $"Conversation database '{DatabasePath}' is already owned by another store instance.",
                ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ConversationStoreException(
                $"Conversation database ownership lock '{OwnershipLockPath}' could not be opened.",
                ex);
        }
    }

    private void ReleaseOwnership()
    {
        _ownershipLock?.Dispose();
        _ownershipLock = null;
    }

    private static async Task RecoverAbandonedTurnsAsync(
        ConversationDbContext context,
        CancellationToken cancellationToken)
    {
        var activeConversationIds = await context.Turns
            .AsNoTracking()
            .Where(turn => turn.CompletedAtUtc == null)
            .Select(turn => turn.ConversationId)
            .Distinct()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (activeConversationIds.Count == 0)
        {
            return;
        }

        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var recoveredAt = DateTimeOffset.UtcNow;
        await context.Turns
            .Where(turn => turn.CompletedAtUtc == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(turn => turn.Outcome, nameof(ConversationTurnOutcome.Interrupted))
                    .SetProperty(turn => turn.CompletedAtUtc, recoveredAt),
                cancellationToken)
            .ConfigureAwait(false);

        await context.Conversations
            .Where(conversation => activeConversationIds.Contains(conversation.Id))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(conversation => conversation.UpdatedAtUtc, recoveredAt)
                    .SetProperty(conversation => conversation.Revision, conversation => conversation.Revision + 1),
                cancellationToken)
            .ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task EnsureGenericProfileAsync(ConversationDbContext context, CancellationToken cancellationToken)
    {
        var profiles = context.Set<AiProfileEntity>();
        if (await profiles.AnyAsync(cancellationToken).ConfigureAwait(false)) return;
        var request = AiProfileDefaults.GenericAssistantRequest;
        var now = DateTimeOffset.UtcNow;
        profiles.Add(new AiProfileEntity
        {
            Id = AiProfileDefaults.GenericAssistantId,
            Name = request.Name,
            Description = request.Description,
            SystemInstruction = request.SystemInstruction,
            Model = request.Model,
            OptionsJson = Serialize(request.Options ?? new ChatRequestOptions())!,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            IsDefault = true
        });
        await SaveChangesAsync(context, "The generic AI profile could not be initialized.", cancellationToken).ConfigureAwait(false);
    }

    private ConversationDbContext CreateContext() => new(_options);

    private static void EnsureRevision(ConversationEntity conversation, long expectedRevision)
    {
        if (conversation.Revision != expectedRevision)
        {
            throw new ConversationConflictException(
                $"Conversation '{conversation.Id}' revision {conversation.Revision} does not match expected revision {expectedRevision}.");
        }
    }

    private void EnsureTurnOwner(Guid conversationId, Guid? ownerId)
    {
        if (_turnOwners.TryGetValue(conversationId, out var currentOwner)
            && currentOwner != (ownerId ?? Guid.Empty))
        {
            throw new ConversationConflictException(
                $"Conversation '{conversationId}' has an active turn owned by another conversation instance.");
        }
    }

    public void ReleaseConversationOwner(Guid conversationId, Guid ownerId)
    {
        try
        {
            using var operation = EnterOperation();
            _mutationGate.Wait();
            try
            {
                if (_turnOwners.TryGetValue(conversationId, out var currentOwner) && currentOwner == ownerId)
                {
                    _turnOwners.Remove(conversationId);
                }
            }
            finally
            {
                _mutationGate.Release();
            }
        }
        catch (ObjectDisposedException)
        {
            // A disposed store has already released its database ownership.
        }
    }

    private static void ValidateFinalization(ConversationTurnEntity turn, ConversationTurnResult result)
    {
        if (!string.Equals(turn.UserMessage, result.UserMessage, StringComparison.Ordinal))
        {
            throw new ConversationConflictException("The finalized user message does not match the stored turn.");
        }

        var assistant = result.CommittedAssistantMessage;
        if (result.Outcome == ConversationTurnOutcome.Completed)
        {
            if (assistant is null || assistant.Role != ChatRole.Assistant)
            {
                throw new ConversationConflictException(
                    "A completed turn requires a committed assistant message.");
            }

            if (result.CompletionStatus != ChatCompletionStatus.Completed)
            {
                throw new ConversationConflictException(
                    "A completed turn requires completion status 'Completed'.");
            }
        }
        else if (assistant is not null)
        {
            throw new ConversationConflictException(
                "Only completed turns may contain a committed assistant message.");
        }

        if (result.Outcome == ConversationTurnOutcome.LengthLimited
            && result.CompletionStatus != ChatCompletionStatus.LengthLimited)
        {
            throw new ConversationConflictException(
                "A length-limited turn requires completion status 'LengthLimited'.");
        }

        if (result.Outcome == ConversationTurnOutcome.FailedGeneration
            && result.CompletionStatus != ChatCompletionStatus.Failed)
        {
            throw new ConversationConflictException(
                "A failed-generation turn requires completion status 'Failed'.");
        }
    }

    private static async Task SaveAndCommitAsync(
        ConversationDbContext context,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        string failureMessage,
        CancellationToken cancellationToken)
    {
        try
        {
            await SaveChangesAsync(context, failureMessage, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ConversationStoreException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ConversationStoreException(failureMessage, ex);
        }
    }

    private static async Task SaveChangesAsync(
        ConversationDbContext context,
        string failureMessage,
        CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex)
        {
            throw MapWriteFailure(ex, failureMessage);
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            throw new ConversationStoreException(failureMessage, ex);
        }
    }

    private static ConversationStoreException MapWriteFailure(DbUpdateException exception, string message)
    {
        // SQLITE_BUSY/SQLITE_LOCKED are concurrency conflicts. Constraint
        // failures (including trigger-raised ABORT/ROLLBACK, code 19) are
        // storage failures and must remain distinguishable from stale or
        // competing conversation state.
        if (exception.InnerException is SqliteException sqlite
            && sqlite.SqliteErrorCode is 5 or 6)
        {
            return new ConversationConflictException(message, exception);
        }

        return new ConversationStoreException(message, exception);
    }

    private static bool IsStorageFailure(Exception exception)
    {
        return exception is DbUpdateException or SqliteException or IOException;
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
            ProfileId = conversation.ProfileId,
            ProfileRevision = conversation.ProfileRevision,
            CreatedAtUtc = conversation.CreatedAtUtc,
            UpdatedAtUtc = conversation.UpdatedAtUtc,
            Revision = conversation.Revision,
            Turns = conversation.Turns
                .OrderBy(turn => turn.Sequence)
                .Select(MapTurn)
                .ToArray()
        };
    }

    private static AiProfile MapProfile(AiProfileEntity profile)
    {
        return new AiProfile
        {
            Id = profile.Id,
            Name = profile.Name,
            Description = profile.Description,
            SystemInstruction = profile.SystemInstruction,
            Model = profile.Model,
            Options = Deserialize<ChatRequestOptions>(profile.OptionsJson) ?? new ChatRequestOptions(),
            CreatedAtUtc = profile.CreatedAtUtc,
            UpdatedAtUtc = profile.UpdatedAtUtc,
            Revision = profile.Revision,
            IsDefault = profile.IsDefault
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

    private OperationLease EnterOperation()
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposeRequested, this);
            _activeOperations++;
        }

        return new OperationLease(this);
    }

    private void ExitOperation()
    {
        lock (_lifecycleGate)
        {
            _activeOperations--;
            if (_activeOperations == 0 && _disposeRequested)
            {
                _operationsDrained?.TrySetResult();
            }
        }
    }

    private readonly struct OperationLease : IDisposable
    {
        private readonly SqliteConversationStore _owner;

        public OperationLease(SqliteConversationStore owner)
        {
            _owner = owner;
        }

        public void Dispose()
        {
            _owner.ExitOperation();
        }
    }
}
