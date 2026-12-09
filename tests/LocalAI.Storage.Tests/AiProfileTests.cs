using LocalAI.Core.Abstractions;
using LocalAI.Core.Conversation;
using LocalAI.Core.Models;
using LocalAI.Core.Persistence;
using LocalAI.Core.Profiles;
using LocalAI.Storage;
using Xunit;

namespace LocalAI.Storage.Tests;

public sealed class AiProfileTests
{
    [Fact]
    public async Task ProfileCrudDuplicationAndDefaultSelection_AreVersioned()
    {
        using var fixture = new ProfileFixture();
        await fixture.Store.InitializeAsync();
        var generic = await fixture.Store.GetDefaultProfileAsync();
        var created = await fixture.Store.CreateProfileAsync(new CreateAiProfileRequest
        {
            Name = "Research",
            Description = "Synthetic test profile",
            SystemInstruction = "Answer with a research-oriented tone.",
            Model = "qwen2.5:7b",
            Options = new ChatRequestOptions { Temperature = 0.4, ContextWindow = 2048 }
        });
        var duplicate = await fixture.Store.DuplicateProfileAsync(created.Id, "Research Copy");

        Assert.NotEqual(created.Id, duplicate.Id);
        Assert.Equal(created.SystemInstruction, duplicate.SystemInstruction);
        var imported = new AiProfile
        {
            Id = Guid.NewGuid(), Name = "Imported", Revision = 7,
            CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow,
            Options = new ChatRequestOptions { Temperature = 0.5 }
        };
        Assert.Contains("\"version\": 1", await fixture.Store.ExportProfilesAsync());
        Assert.Equal(imported.Id, (await fixture.Store.ImportProfilesAsync(AiProfileJson.Export([imported]))).Single().Id);
        await Assert.ThrowsAsync<ConversationConflictException>(() => fixture.Store.UpdateProfileAsync(
            created.Id, created.Revision + 1, new UpdateAiProfileRequest { Name = "stale" }));
        await fixture.Store.SetDefaultProfileAsync(created.Id, created.Revision);
        Assert.Equal(created.Id, (await fixture.Store.GetDefaultProfileAsync()).Id);
        await Assert.ThrowsAsync<ConversationConflictException>(() => fixture.Store.DeleteProfileAsync(created.Id, created.Revision + 1));
        await fixture.Store.DeleteProfileAsync(duplicate.Id, duplicate.Revision);
        await fixture.Store.SetDefaultProfileAsync(generic.Id, (await fixture.Store.GetProfileAsync(generic.Id)).Revision);
        var genericRevision = (await fixture.Store.GetProfileAsync(generic.Id)).Revision;
        await Assert.ThrowsAsync<ConversationConflictException>(() => fixture.Store.DeleteProfileAsync(generic.Id, genericRevision));
    }

    [Fact]
    public void ResolutionAndJsonImport_ValidateAndApplyOverridePrecedence()
    {
        var profile = new AiProfile
        {
            Id = Guid.NewGuid(), Name = "Base", Revision = 4,
            CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow,
            Model = "profile-model", SystemInstruction = "profile instruction",
            Options = new ChatRequestOptions { Temperature = 0.2, ContextWindow = 4096, KeepAlive = TimeSpan.FromMinutes(1) }
        };
        var resolved = AiProfileResolver.Resolve(profile, new ProfileResolutionOverrides
        {
            Model = "override-model",
            Options = new ChatRequestOptions { Temperature = 0.8 }
        });
        Assert.Equal("override-model", resolved.Model);
        Assert.Equal("profile instruction", resolved.SystemInstruction);
        Assert.Equal(0.8, resolved.Options.Temperature);
        Assert.Equal(4096, resolved.Options.ContextWindow);

        var roundTrip = AiProfileJson.Import(AiProfileJson.Export([profile]));
        Assert.Equal(profile.Id, roundTrip.Single().Id);
        Assert.Throws<ArgumentException>(() => AiProfileJson.Import("{\"version\":2,\"profiles\":[]}"));
        Assert.Throws<ArgumentException>(() => AiProfileResolver.Validate("", null, null, new ChatRequestOptions()));
    }

    [Fact]
    public async Task ProfileConversation_SnapshotsConfigurationAndProvenance()
    {
        using var fixture = new ProfileFixture();
        await fixture.Store.InitializeAsync();
        var profile = await fixture.Store.CreateProfileAsync(new CreateAiProfileRequest
        {
            Name = "Snapshot",
            SystemInstruction = "Snapshot instruction",
            Model = "snapshot-model",
            Options = new ChatRequestOptions { ContextWindow = 1234 }
        });
        using var conversation = await ChatConversation.CreateFromProfileAsync(
            new NoOpProvider(), fixture.Store, fixture.Store, profile.Id,
            providerDefaults: new ProfileResolutionDefaults
            {
                Model = "host-default-model",
                Options = new ChatRequestOptions { Temperature = 0.1, ContextWindow = 4096, MaxOutputTokens = 128, KeepAlive = TimeSpan.FromMinutes(15) }
            });
        var created = await fixture.Store.GetConversationAsync(conversation.ConversationId!.Value);
        Assert.Equal(profile.Id, created.ProfileId);
        Assert.Equal(profile.Revision, created.ProfileRevision);
        Assert.Equal("Snapshot instruction", created.SystemInstruction);
        Assert.Equal(1234, created.RequestOptions!.ContextWindow);

        var updated = await fixture.Store.UpdateProfileAsync(profile.Id, profile.Revision, new UpdateAiProfileRequest
        {
            Name = "Changed", SystemInstruction = "Changed instruction", Model = "other-model",
            Options = new ChatRequestOptions { ContextWindow = 999 }
        });
        await fixture.Store.DeleteProfileAsync(updated.Id, updated.Revision);
        var restored = await fixture.Store.GetConversationAsync(created.Id);
        Assert.Equal("Snapshot instruction", restored.SystemInstruction);
        Assert.Equal("snapshot-model", restored.Model);
        Assert.Equal(1234, restored.RequestOptions!.ContextWindow);
    }

    [Fact]
    public void InMemoryProfileConstruction_UsesResolvedSnapshot()
    {
        var profile = new AiProfile
        {
            Id = Guid.NewGuid(), Name = "Memory", Revision = 2,
            CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow,
            SystemInstruction = "memory instruction", Model = "memory-model",
            Options = new ChatRequestOptions { Temperature = 0.3 }
        };
        using var conversation = ChatConversation.FromProfile(new NoOpProvider(), profile);
        Assert.Null(conversation.ProfileId); // in-memory conversations have no database provenance
        Assert.Equal("memory-model", conversation.Model);
        Assert.Equal("memory instruction", conversation.History.Single().Content);
        Assert.Equal(0.3, conversation.RequestOptions!.Temperature);
    }

    [Fact]
    public async Task ProfileOperations_HonorCancellation()
    {
        using var fixture = new ProfileFixture();
        await fixture.Store.InitializeAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Store.ListProfilesAsync(cancellation.Token));
    }

    private sealed class ProfileFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "localai-profile-tests", Guid.NewGuid().ToString("N"));
        public SqliteConversationStore Store { get; }
        public ProfileFixture()
        {
            Directory.CreateDirectory(_directory);
            Store = new SqliteConversationStore(Path.Combine(_directory, "profiles.db"));
        }
        public void Dispose()
        {
            Store.Dispose();
            try { Directory.Delete(_directory, recursive: true); } catch { }
        }
    }

    private sealed class NoOpProvider : IStreamingChatProvider
    {
        public string ProviderId => "test";
        public Task<ChatResponse> SendChatAsync(ChatRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModelInfo>>([]);
        public Task<bool> IsModelAvailableAsync(string modelName, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async IAsyncEnumerable<ChatStreamEvent> StreamChatAsync(ChatRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default) { await Task.CompletedTask; yield break; }
        public void Dispose() { }
    }
}
