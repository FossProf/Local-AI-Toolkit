using System.Runtime.CompilerServices;
using System.IO;
using LocalAI.Chat.Wpf;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Attachments;
using LocalAI.Core.Context;
using LocalAI.Core.Models;
using LocalAI.Core.Persistence;
using LocalAI.Core.Profiles;
using Xunit;

namespace LocalAI.Chat.Wpf.Tests;

public sealed class ChatViewModelTests
{
    [Fact]
    public async Task AttachmentCanBeIncludedForOneRequestWithAttributionAndNoAbsolutePath()
    {
        const string text = "FIXTURE_EXCERPT\nFAR_END_PRIVATE";
        using var source = new AttachmentFixture("report.txt", text);
        using var provider = new FakeProvider();
        await using var viewModel = new ChatViewModel(provider,
            attachmentLimits: new AttachmentLimits { MaxExcerptCharacters = 15 });
        await viewModel.InitializeAsync();
        await viewModel.AddAttachmentsAsync([source.Path]);
        var attachment = Assert.Single(viewModel.Attachments);
        Assert.False(attachment.Included);
        Assert.True(attachment.IsReady, attachment.StatusText);
        Assert.Contains("Excerpt", attachment.StatusText, StringComparison.Ordinal);

        viewModel.InputText = "without attachment";
        await viewModel.SendAsync();
        Assert.DoesNotContain("FIXTURE_EXCERPT", RequestText(provider), StringComparison.Ordinal);
        await viewModel.SetAttachmentIncludedAsync(attachment.Id, true);
        viewModel.InputText = "with attachment";
        await viewModel.SendAsync([new HostContextItem
        {
            Id = Guid.NewGuid(), Source = "synthetic host", Content = "HOST_FIXTURE", Scope = HostContextScope.Request
        }]);

        var context = Assert.Single(provider.LastRequest!.Messages.Where(message =>
            message.Content.Contains("[BEGIN HOST CONTEXT]", StringComparison.Ordinal)));
        Assert.Equal(ChatRole.User, context.Role);
        Assert.Contains("Attachment: report.txt", context.Content, StringComparison.Ordinal);
        Assert.Contains("FIXTURE_EXCERPT", context.Content, StringComparison.Ordinal);
        Assert.Contains("HOST_FIXTURE", context.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("FAR_END_PRIVATE", context.Content, StringComparison.Ordinal);
        Assert.DoesNotContain(source.PrivateDirectoryName, RequestText(provider), StringComparison.Ordinal);
        Assert.Equal(text, File.ReadAllText(source.Path));
        Assert.False(Assert.Single(viewModel.Attachments).Included);

        viewModel.InputText = "after one-shot request";
        await viewModel.SendAsync();
        Assert.DoesNotContain("FIXTURE_EXCERPT", RequestText(provider), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OversizedCombinedContextKeepsDraftAndAttachmentSelection()
    {
        using var source = new AttachmentFixture("large.txt", new string('b', 280));
        using var provider = new FakeProvider();
        await using var viewModel = new ChatViewModel(provider);
        await viewModel.InitializeAsync();
        await viewModel.ReplaceContextAsync([new HostContextItem
        {
            Id = Guid.NewGuid(), Source = "host budget fixture", Content = new string('a', 380)
        }], new ContextBudget { MaxCharacters = 700 });
        await viewModel.AddAttachmentsAsync([source.Path]);
        var attachment = Assert.Single(viewModel.Attachments);
        await viewModel.SetAttachmentIncludedAsync(attachment.Id, true);

        viewModel.InputText = "preserve this draft";
        await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.SendAsync());
        Assert.Equal("preserve this draft", viewModel.InputText);
        Assert.True(Assert.Single(viewModel.Attachments).Included);
        Assert.Empty(viewModel.Messages);
        Assert.Null(provider.LastRequest);

        await viewModel.RemoveAttachmentAsync(attachment.Id);
        await viewModel.SendAsync();
        Assert.Contains("host budget fixture", RequestText(provider), StringComparison.Ordinal);
        Assert.DoesNotContain("Attachment: large.txt", RequestText(provider), StringComparison.Ordinal);
        Assert.Empty(viewModel.Attachments);
    }

    [Fact]
    public async Task ConversationReplacementClearsAttachmentsAndIndependentChatsDoNotShareThem()
    {
        using var source = new AttachmentFixture("source.txt", "ISOLATED_ATTACHMENT");
        using var firstProvider = new FakeProvider();
        using var secondProvider = new FakeProvider();
        await using var first = new ChatViewModel(firstProvider);
        await using var second = new ChatViewModel(secondProvider);
        await first.InitializeAsync();
        await second.InitializeAsync();
        await first.AddAttachmentsAsync([source.Path]);
        await first.SetAttachmentIncludedAsync(Assert.Single(first.Attachments).Id, true);

        Assert.Empty(second.Attachments);
        second.InputText = "independent chat";
        await second.SendAsync();
        Assert.DoesNotContain("ISOLATED_ATTACHMENT", RequestText(secondProvider), StringComparison.Ordinal);

        await first.NewConversationAsync();
        Assert.Empty(first.Attachments);
        first.InputText = "replacement chat";
        await first.SendAsync();
        Assert.DoesNotContain("ISOLATED_ATTACHMENT", RequestText(firstProvider), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AttachmentMutationsUseSharedHostAdmissionAndRejectNetworkSelection()
    {
        using var source = new AttachmentFixture("report.txt", "local synthetic reference");
        using var provider = new FakeProvider();
        using var coordinator = new OperationCoordinator();
        await using var viewModel = new ChatViewModel(provider, coordinator: coordinator);
        await viewModel.InitializeAsync();
        using (await coordinator.EnterAsync())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.AddAttachmentsAsync([source.Path]));
        }
        Assert.Empty(viewModel.Attachments);

        await viewModel.AddAttachmentsAsync([@"\\PRIVATE_HOST\PRIVATE_SHARE\report.txt"]);
        var rejected = Assert.Single(viewModel.Attachments);
        Assert.Equal(AttachmentExtractionStatus.ReadFailed, rejected.Status);
        Assert.Equal("report.txt", rejected.Name);
        Assert.DoesNotContain("PRIVATE_", rejected.StatusText, StringComparison.Ordinal);
    }

    private static string RequestText(FakeProvider provider) =>
        string.Join("\n", provider.LastRequest!.Messages.Select(message => message.Content));

    private sealed class AttachmentFixture : IDisposable
    {
        private readonly string _directory;

        public AttachmentFixture(string name, string content)
        {
            PrivateDirectoryName = "private-attachment-" + Guid.NewGuid().ToString("N");
            _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), PrivateDirectoryName);
            Directory.CreateDirectory(_directory);
            Path = System.IO.Path.Combine(_directory, name);
            File.WriteAllText(Path, content);
        }

        public string PrivateDirectoryName { get; }
        public string Path { get; }

        public void Dispose()
        {
            File.Delete(Path);
            Directory.Delete(_directory);
        }
    }

    [Fact]
    public async Task SendStreamsContentAndSeparatesReasoning()
    {
        using var provider = new FakeProvider();
        await using var viewModel = new ChatViewModel(provider);
        await viewModel.InitializeAsync();
        viewModel.InputText = "hello";

        await viewModel.SendAsync();

        Assert.Equal(ChatViewState.Completed, viewModel.State);
        Assert.Equal("hello", viewModel.Messages[0].Content);
        Assert.Equal("world", viewModel.Messages[1].Content);
        Assert.Contains(viewModel.Messages, item => item.IsReasoning && item.Content == "private reasoning");
        Assert.DoesNotContain(viewModel.Messages, item => !item.IsReasoning && item.Content.Contains("private reasoning", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RequestScopedContextIsForwardedOnlyForExplicitSend()
    {
        using var provider = new FakeProvider();
        await using var viewModel = new ChatViewModel(provider);
        await viewModel.InitializeAsync();
        viewModel.InputText = "first";
        await viewModel.SendAsync([new HostContextItem
        {
            Id = Guid.NewGuid(), Source = "synthetic", Content = "REQUEST_ONLY", Scope = HostContextScope.Request
        }]);

        Assert.Contains("REQUEST_ONLY", provider.LastRequest!.Messages.Single(message => message.Content.Contains("HOST CONTEXT", StringComparison.Ordinal)).Content);
        viewModel.InputText = "second";
        await viewModel.SendAsync();
        Assert.DoesNotContain("REQUEST_ONLY", string.Join("\n", provider.LastRequest!.Messages.Select(message => message.Content)));
    }

    [Fact]
    public async Task ClearContextRemovesConversationContextWithoutCreatingHistory()
    {
        using var provider = new FakeProvider();
        await using var viewModel = new ChatViewModel(provider);
        await viewModel.InitializeAsync();
        await viewModel.ReplaceContextAsync([new HostContextItem
        {
            Id = Guid.NewGuid(), Source = "synthetic", Content = "CLEAR_ME", Scope = HostContextScope.Conversation
        }]);
        await viewModel.ClearContextAsync();
        viewModel.InputText = "input";
        await viewModel.SendAsync();

        Assert.DoesNotContain("CLEAR_ME", string.Join("\n", provider.LastRequest!.Messages.Select(message => message.Content)));
    }

    [Fact]
    public async Task MessagePresentationUsesExplicitRoleAndResponseMetadata()
    {
        using var provider = new FakeProvider();
        var profile = Profile("Inspection profile", "system", "configured-model");
        await using var viewModel = new ChatViewModel(provider, profileStore: new FakeProfileStore(profile));
        await viewModel.InitializeAsync();
        viewModel.InputText = "technical prompt";

        await viewModel.SendAsync();

        var user = viewModel.Messages.Single(message => message.IsUser);
        var assistant = viewModel.Messages.Single(message => message.IsAssistant);
        var reasoning = viewModel.Messages.Single(message => message.IsReasoning);
        Assert.Equal("You", user.SpeakerLabel);
        Assert.Equal("Assistant", assistant.SpeakerLabel);
        Assert.Equal("fake", assistant.ModelName);
        Assert.Equal("Inspection profile", assistant.ProfileIdentity);
        Assert.NotNull(user.TimestampUtc);
        Assert.NotNull(assistant.TimestampUtc);
        Assert.Equal("Reasoning", reasoning.SpeakerLabel);
    }

    [Fact]
    public async Task OverlappingSendIsRejectedByCommandState()
    {
        using var provider = new FakeProvider(block: true);
        await using var viewModel = new ChatViewModel(provider);
        await viewModel.InitializeAsync();
        viewModel.InputText = "one";
        var first = viewModel.SendAsync();
        await provider.Started.Task;
        viewModel.InputText = "two";
        Assert.False(viewModel.CanSend);
        viewModel.Cancel();
        await first;
    }

    [Fact]
    public async Task SendRemainsRejectedUntilCancellationCleanupCompletes()
    {
        using var provider = new FakeProvider(block: true);
        await using var viewModel = new ChatViewModel(provider);
        await viewModel.InitializeAsync();
        viewModel.InputText = "MARKER_A";
        var first = viewModel.SendAsync();
        await provider.Started.Task;

        viewModel.Cancel();
        viewModel.InputText = "S85_RECOVERY_OK";

        Assert.Equal(ChatViewState.Cancelling, viewModel.State);
        Assert.False(viewModel.CanSend);
        await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.SendAsync());
        await first;
    }

    [Fact]
    public async Task ProfileSelectionCreatesExplicitSnapshotForNextRequest()
    {
        using var provider = new FakeProvider();
        var first = Profile("First", "first-system", "first-model");
        var second = Profile("Second", "second-system", "second-model");
        await using var viewModel = new ChatViewModel(provider, profileStore: new FakeProfileStore(first, second));
        await viewModel.InitializeAsync();

        await viewModel.SelectProfileAsync(second);
        viewModel.InputText = "hello";
        await viewModel.SendAsync();

        Assert.Equal(second.Id, viewModel.SelectedProfile!.Id);
        Assert.Equal("second-model", provider.LastRequest!.Model);
        Assert.Equal("second-system", provider.LastRequest.Messages[0].Content);
    }

    [Fact]
    public async Task FailedSendMarksAssistantIncompleteAndDisablesPersistenceFaultedSend()
    {
        using var provider = new FakeProvider(fail: true);
        await using var viewModel = new ChatViewModel(provider);
        await viewModel.InitializeAsync();
        viewModel.InputText = "hello";

        await viewModel.SendAsync();

        Assert.Equal(ChatViewState.Failed, viewModel.State);
        Assert.Contains(viewModel.Messages, item => item.IsIncomplete && item.StatusText == "Incomplete — failed");
        viewModel.InputText = "retry";
        Assert.True(viewModel.CanSend);
    }

    [Fact]
    public async Task RepeatedDisposeAwaitsSameShutdownAndRejectsNewSend()
    {
        using var provider = new FakeProvider(block: true);
        var viewModel = new ChatViewModel(provider);
        await viewModel.InitializeAsync();
        viewModel.InputText = "one";
        var send = viewModel.SendAsync();
        await provider.Started.Task;

        var first = viewModel.DisposeAsync().AsTask();
        var second = viewModel.DisposeAsync().AsTask();
        await Task.WhenAll(first, second, send);

        Action invokeSend = () => { viewModel.SendAsync(); };
        Assert.Throws<ObjectDisposedException>(invokeSend);
    }

    [Fact]
    public async Task DisposeDuringInitializationCancelsAndAwaitsInitialization()
    {
        using var provider = new FakeProvider(blockHealth: true);
        var viewModel = new ChatViewModel(provider);
        var initialize = viewModel.InitializeAsync();
        await provider.HealthStarted.Task;

        await viewModel.DisposeAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => initialize);
    }

    [Fact]
    public async Task ReadinessChecksTheSelectedConversationModel()
    {
        using var provider = new FakeProvider(modelAvailable: false);
        var profile = Profile("Selected", "system", "selected-model");
        await using var viewModel = new ChatViewModel(provider, profileStore: new FakeProfileStore(profile));

        await viewModel.InitializeAsync();

        Assert.Equal("selected-model", viewModel.SelectedModel);
        Assert.Equal("Unavailable", viewModel.ModelAvailability);
    }

    [Fact]
    public async Task ProfileSelectionIsRejectedDuringGeneration()
    {
        using var provider = new FakeProvider(block: true);
        var first = Profile("First", "first-system", "first-model");
        var second = Profile("Second", "second-system", "second-model");
        await using var viewModel = new ChatViewModel(provider, profileStore: new FakeProfileStore(first, second));
        await viewModel.InitializeAsync();
        viewModel.InputText = "one";
        var send = viewModel.SendAsync();
        await provider.Started.Task;

        await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.SelectProfileAsync(second));
        Assert.Equal(first.Id, viewModel.SelectedProfile!.Id);
        viewModel.Cancel();
        await send;
    }

    [Fact]
    public async Task RefreshProfilesDoesNotCreateOrReplaceConversation()
    {
        using var provider = new FakeProvider();
        var first = Profile("First", "first-system", "first-model");
        await using var viewModel = new ChatViewModel(provider, profileStore: new FakeProfileStore(first));
        await viewModel.InitializeAsync();
        var conversationId = viewModel.ConversationId;

        await viewModel.RefreshProfilesAsync();

        Assert.Equal(conversationId, viewModel.ConversationId);
        Assert.Equal(first.Id, viewModel.SelectedProfile!.Id);
    }

    [Fact]
    public async Task HostNavigationCallbacksOwnNewConversationAndProfileSelection()
    {
        using var provider = new FakeProvider();
        var first = Profile("First", "first-system", "first-model");
        var second = Profile("Second", "second-system", "second-model");
        var newRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var profileRequested = new TaskCompletionSource<AiProfile>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var viewModel = new ChatViewModel(provider, profileStore: new FakeProfileStore(first, second),
            hostNewConversation: _ => { newRequested.TrySetResult(); return Task.CompletedTask; },
            hostProfileSelection: (profile, _) => { profileRequested.TrySetResult(profile); return Task.CompletedTask; });
        await viewModel.InitializeAsync();

        await viewModel.NewConversationAsync();
        await viewModel.SelectProfileAsync(second);

        await newRequested.Task;
        Assert.Same(second, await profileRequested.Task);
    }

    private static AiProfile Profile(string name, string instruction, string model) => new()
    {
        Id = Guid.NewGuid(), Name = name, SystemInstruction = instruction, Model = model,
        CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow, Revision = 1
    };

    private sealed class FakeProvider : IStreamingChatProvider
    {
        private readonly bool _block;
        private readonly bool _fail;
        private readonly bool _blockHealth;
        private readonly bool _modelAvailable;
        public FakeProvider(bool block = false, bool fail = false, bool blockHealth = false, bool modelAvailable = true) { _block = block; _fail = fail; _blockHealth = blockHealth; _modelAvailable = modelAvailable; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource HealthStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ChatRequest? LastRequest { get; private set; }
        public string ProviderId => "fake";
        public Task<ChatResponse> SendChatAsync(ChatRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModelInfo>>([]);
        public Task<bool> IsModelAvailableAsync(string modelName, CancellationToken cancellationToken = default) => Task.FromResult(_modelAvailable);
        public async Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken = default)
        {
            if (_blockHealth)
            {
                HealthStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            return new ProviderHealthStatus { ProviderId = ProviderId, IsReachable = true, IsReady = true };
        }
        public async IAsyncEnumerable<ChatStreamEvent> StreamChatAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            Started.TrySetResult();
            if (_fail) throw new InvalidOperationException("synthetic provider failure");
            if (_block) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            yield return new ChatStreamDelta { Reasoning = "private reasoning" };
            yield return new ChatStreamDelta { Content = "world" };
            yield return new ChatStreamCompleted { Model = "fake", Status = ChatCompletionStatus.Completed };
        }
        public void Dispose() { }
    }

    private sealed class FakeProfileStore(params AiProfile[] profiles) : IAiProfileStore
    {
        public Task<IReadOnlyList<AiProfile>> ListProfilesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AiProfile>>(profiles);
        public Task<AiProfile> GetProfileAsync(Guid profileId, CancellationToken cancellationToken = default) => Task.FromResult(profiles.Single(p => p.Id == profileId));
        public Task<AiProfile> GetDefaultProfileAsync(CancellationToken cancellationToken = default) => Task.FromResult(profiles[0]);
        public Task<AiProfile> CreateProfileAsync(CreateAiProfileRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AiProfile> DuplicateProfileAsync(Guid profileId, string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> ExportProfilesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AiProfile>> ImportProfilesAsync(string json, AiProfileImportOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AiProfile>> ImportProfilesAsync(string json, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<AiProfile> UpdateProfileAsync(Guid profileId, long expectedRevision, UpdateAiProfileRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SetDefaultProfileAsync(Guid profileId, long expectedRevision, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteProfileAsync(Guid profileId, long expectedRevision, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

}
