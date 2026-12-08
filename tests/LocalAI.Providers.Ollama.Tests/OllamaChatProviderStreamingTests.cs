using System.Net;
using System.Text;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Models;
using Xunit;

namespace LocalAI.Providers.Ollama.Tests;

public class OllamaChatProviderStreamingTests
{
    private static HttpResponseMessage Ndjson(params string[] lines)
    {
        var payload = string.Join("\n", lines) + "\n";
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/x-ndjson")
        };
    }

    private static async Task<List<ChatStreamEvent>> CollectAsync(OllamaChatProvider provider, ChatRequest request, CancellationToken cancellationToken = default)
    {
        var events = new List<ChatStreamEvent>();
        await foreach (var e in provider.StreamChatAsync(request, cancellationToken))
        {
            events.Add(e);
        }

        return events;
    }

    private static ChatRequest Request(string content = "hi") => new() { Messages = [ChatMessage.User(content)] };

    [Fact]
    public void OllamaProvider_ImplementsStreamingContract()
    {
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new { })));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);
        Assert.IsAssignableFrom<IStreamingChatProvider>(p);
        Assert.IsAssignableFrom<IChatProvider>(p);
    }

    [Fact]
    public async Task StreamChatAsync_YieldsIncrementallyBeforeCompletion()
    {
        var stream = new GatedReadStream();
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(stream)
        }));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, true);

        stream.Write("{\"model\":\"qwen2.5:7b\",\"message\":{\"role\":\"assistant\",\"content\":\"Hello\"},\"done\":false}\n");

        await using var e = p.StreamChatAsync(Request()).GetAsyncEnumerator();
        Assert.True(await e.MoveNextAsync());
        var first = Assert.IsType<ChatStreamDelta>(e.Current);
        Assert.Equal("Hello", first.Content);
        Assert.Null(first.Reasoning);
        Assert.Contains("\"stream\":true", h.LastRequestBody);

        var next = e.MoveNextAsync();
        Assert.False(next.IsCompleted);

        stream.Write("{\"model\":\"qwen2.5:7b\",\"message\":{\"role\":\"assistant\",\"content\":\" world\"},\"done\":false}\n");
        Assert.True(await next);
        Assert.Equal(" world", Assert.IsType<ChatStreamDelta>(e.Current).Content);

        var final = e.MoveNextAsync();
        stream.Write("{\"model\":\"qwen2.5:7b\",\"done\":true,\"done_reason\":\"stop\",\"prompt_eval_count\":4,\"eval_count\":2,\"eval_duration\":20000000}\n");
        stream.Complete();
        Assert.True(await final);
        var terminal = Assert.IsType<ChatStreamCompleted>(e.Current);
        Assert.Equal(ChatCompletionStatus.Completed, terminal.Status);
        Assert.True(terminal.IsSuccess);
        Assert.Equal("qwen2.5:7b", terminal.Model);
        Assert.Equal("stop", terminal.FinishReason);
        Assert.Equal(4, terminal.Usage!.PromptTokenCount);
        Assert.Equal(2, terminal.Usage.CompletionTokenCount);
        Assert.Equal(TimeSpan.FromMilliseconds(20), terminal.Timing!.EvalDuration);
        Assert.False(await e.MoveNextAsync());
    }

    [Fact]
    public async Task StreamChatAsync_SeparatesReasoningAndContent()
    {
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(Ndjson(
            "{\"message\":{\"role\":\"assistant\",\"thinking\":\"think\"},\"done\":false}",
            "{\"message\":{\"role\":\"assistant\",\"content\":\"answer\"},\"done\":false}",
            "{\"model\":\"qwen2.5:7b\",\"done\":true,\"done_reason\":\"stop\"}")));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);

        var events = await CollectAsync(p, Request());

        Assert.Equal(3, events.Count);
        var reasoning = Assert.IsType<ChatStreamDelta>(events[0]);
        Assert.Equal("think", reasoning.Reasoning);
        Assert.Null(reasoning.Content);
        var content = Assert.IsType<ChatStreamDelta>(events[1]);
        Assert.Equal("answer", content.Content);
        Assert.Null(content.Reasoning);
        Assert.IsType<ChatStreamCompleted>(events[2]);
    }

    [Fact]
    public async Task StreamChatAsync_LengthLimitedTerminalIsNotSuccess()
    {
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(Ndjson(
            "{\"message\":{\"role\":\"assistant\",\"content\":\"partial\"},\"done\":false}",
            "{\"model\":\"qwen2.5:7b\",\"done\":true,\"done_reason\":\"length\"}")));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);

        var events = await CollectAsync(p, Request());

        var terminal = Assert.IsType<ChatStreamCompleted>(events[^1]);
        Assert.Equal(ChatCompletionStatus.LengthLimited, terminal.Status);
        Assert.False(terminal.IsSuccess);
        Assert.Equal("length", terminal.FinishReason);
    }

    [Fact]
    public async Task StreamChatAsync_EmptyFragmentsAreSkipped()
    {
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(Ndjson(
            "{\"message\":{\"role\":\"assistant\",\"content\":\"\"},\"done\":false}",
            "{\"message\":{\"role\":\"assistant\"},\"done\":false}",
            "{\"model\":\"qwen2.5:7b\",\"done\":true,\"done_reason\":\"stop\"}")));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);

        var events = await CollectAsync(p, Request());

        Assert.Single(events);
        Assert.IsType<ChatStreamCompleted>(events[0]);
    }

    [Fact]
    public async Task StreamChatAsync_MalformedRecord_ThrowsMalformedResponse()
    {
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(Ndjson(
            "{\"message\":{\"role\":\"assistant\",\"content\":\"ok\"},\"done\":false}",
            "not-json")));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);

        var ex = await Assert.ThrowsAsync<AiProviderException>(() => CollectAsync(p, Request()));
        Assert.Equal(AiProviderErrorCategory.MalformedResponse, ex.Category);
    }

    [Fact]
    public async Task StreamChatAsync_PrematureEof_ThrowsMalformedResponse()
    {
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(Ndjson(
            "{\"message\":{\"role\":\"assistant\",\"content\":\"ok\"},\"done\":false}")));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);

        var ex = await Assert.ThrowsAsync<AiProviderException>(() => CollectAsync(p, Request()));
        Assert.Equal(AiProviderErrorCategory.MalformedResponse, ex.Category);
    }

    [Fact]
    public async Task StreamChatAsync_ProviderErrorRecord_ThrowsProviderRejected()
    {
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(Ndjson("{\"error\":\"model exploded\"}")));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);

        var ex = await Assert.ThrowsAsync<AiProviderException>(() => CollectAsync(p, Request()));
        Assert.Equal(AiProviderErrorCategory.ProviderRejected, ex.Category);
        Assert.Equal("model exploded", ex.ProviderDetail);
    }

    [Fact]
    public async Task StreamChatAsync_HttpError_IsClassified()
    {
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new { error = "nope" }, HttpStatusCode.NotFound)));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);

        var ex = await Assert.ThrowsAsync<AiProviderException>(() => CollectAsync(p, Request()));
        Assert.Equal(AiProviderErrorCategory.ModelUnavailable, ex.Category);
        Assert.Equal(404, ex.HttpStatusCode);
    }

    [Fact]
    public async Task StreamChatAsync_CallerCancellation_TakesPrecedence()
    {
        var stream = new GatedReadStream();
        stream.Write("{\"message\":{\"role\":\"assistant\",\"content\":\"partial\"},\"done\":false}\n");
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(stream)
        }));
        using var p = new OllamaChatProvider(new OllamaOptions { InferenceTimeout = TimeSpan.FromSeconds(30) }, h, true);
        using var cts = new CancellationTokenSource();

        await using var e = p.StreamChatAsync(Request(), cts.Token).GetAsyncEnumerator();
        Assert.True(await e.MoveNextAsync());
        var pending = e.MoveNextAsync();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
    }

    [Fact]
    public async Task StreamChatAsync_DeadlineDuringStream_IsClassified()
    {
        var stream = new GatedReadStream();
        stream.Write("{\"message\":{\"role\":\"assistant\",\"content\":\"partial\"},\"done\":false}\n");
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(stream)
        }));
        using var p = new OllamaChatProvider(new OllamaOptions { InferenceTimeout = TimeSpan.FromMilliseconds(150) }, h, true);

        await using var e = p.StreamChatAsync(Request()).GetAsyncEnumerator();
        Assert.True(await e.MoveNextAsync());
        var pending = e.MoveNextAsync();

        var ex = await Assert.ThrowsAsync<AiProviderException>(async () => await pending);
        Assert.Equal(AiProviderErrorCategory.Timeout, ex.Category);
        Assert.True(ex.IsTransient);
    }

    [Fact]
    public async Task StreamChatAsync_DeadlineWhileQueued_IncludesQueueWait()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var h = new StubHttpMessageHandler(async (_, ct) =>
        {
            started.TrySetResult(true);
            await release.Task.WaitAsync(ct);
            return StubHttpMessageHandler.JsonResponse(new { models = Array.Empty<object>() });
        });
        using var p = new OllamaChatProvider(new OllamaOptions
        {
            MaxConcurrency = 1,
            InferenceTimeout = TimeSpan.FromMilliseconds(200),
            HealthTimeout = TimeSpan.FromSeconds(30)
        }, h, false);

        var holder = p.ListModelsAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var ex = await Assert.ThrowsAsync<AiProviderException>(() => CollectAsync(p, Request()));
        Assert.Equal(AiProviderErrorCategory.Timeout, ex.Category);

        release.TrySetResult(true);
        await holder;
    }

    [Fact]
    public async Task StreamChatAsync_EarlyDispose_ReleasesGateAndEmitsEarlyExit()
    {
        var sink = new List<ProviderOperationDiagnostic>();
        var stream = new GatedReadStream();
        stream.Write("{\"message\":{\"role\":\"assistant\",\"content\":\"partial\"},\"done\":false}\n");
        var streaming = true;
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(streaming
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) }
            : StubHttpMessageHandler.JsonResponse(new { model = "qwen2.5:7b", message = new { role = "assistant", content = "ok" }, done = true, done_reason = "stop" })));
        using var p = new OllamaChatProvider(new OllamaOptions { MaxConcurrency = 1 }, h, true, sink.Add);

        var e = p.StreamChatAsync(Request()).GetAsyncEnumerator();
        Assert.True(await e.MoveNextAsync());
        Assert.Equal(1, p.ActiveOperationCount);

        await e.DisposeAsync();
        Assert.Equal(0, p.ActiveOperationCount);

        var diag = Assert.Single(sink);
        Assert.Equal("early-exit", diag.Outcome);
        Assert.Null(diag.ErrorCategory);

        streaming = false;
        var response = await p.SendChatAsync(Request());
        Assert.Equal("ok", response.Content);
    }

    [Fact]
    public async Task StreamChatAsync_ProviderDisposed_DuringStream_IsClassified()
    {
        var stream = new GatedReadStream();
        stream.Write("{\"message\":{\"role\":\"assistant\",\"content\":\"partial\"},\"done\":false}\n");
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(stream)
        }));
        var p = new OllamaChatProvider(new OllamaOptions { InferenceTimeout = TimeSpan.FromSeconds(30) }, h, true);

        var e = p.StreamChatAsync(Request()).GetAsyncEnumerator();
        Assert.True(await e.MoveNextAsync());
        var pending = e.MoveNextAsync();
        p.Dispose();

        var ex = await Assert.ThrowsAsync<AiProviderException>(async () => await pending);
        Assert.Equal(AiProviderErrorCategory.Disposed, ex.Category);
        Assert.True(p.ResourcesDisposed);
    }

    [Fact]
    public async Task StreamChatAsync_SubsequentRequest_AfterFailure_Succeeds()
    {
        var calls = 0;
        var h = new StubHttpMessageHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(calls == 1
                ? Ndjson("not-json")
                : StubHttpMessageHandler.JsonResponse(new { model = "qwen2.5:7b", message = new { role = "assistant", content = "ok" }, done = true, done_reason = "stop" }));
        });
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);

        var ex = await Assert.ThrowsAsync<AiProviderException>(() => CollectAsync(p, Request()));
        Assert.Equal(AiProviderErrorCategory.MalformedResponse, ex.Category);

        var response = await p.SendChatAsync(Request());
        Assert.Equal("ok", response.Content);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task StreamChatAsync_EmitsSingleTerminalDiagnostic()
    {
        var sink = new List<ProviderOperationDiagnostic>();
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(Ndjson(
            "{\"message\":{\"role\":\"assistant\",\"content\":\"a\"},\"done\":false}",
            "{\"message\":{\"role\":\"assistant\",\"content\":\"b\"},\"done\":false}",
            "{\"model\":\"qwen2.5:7b\",\"done\":true,\"done_reason\":\"stop\"}")));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false, sink.Add);

        await CollectAsync(p, Request());

        var diag = Assert.Single(sink);
        Assert.Equal("chat-stream", diag.Operation);
        Assert.Equal("completed", diag.Outcome);
        Assert.Equal(ChatCompletionStatus.Completed, diag.CompletionStatus);
        Assert.Null(diag.ErrorCategory);
    }

    [Fact]
    public async Task StreamChatAsync_LengthLimitedDiagnostic()
    {
        var sink = new List<ProviderOperationDiagnostic>();
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(Ndjson(
            "{\"model\":\"qwen2.5:7b\",\"done\":true,\"done_reason\":\"length\"}")));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false, sink.Add);

        await CollectAsync(p, Request());

        var diag = Assert.Single(sink);
        Assert.Equal("length-limited", diag.Outcome);
        Assert.Equal(ChatCompletionStatus.LengthLimited, diag.CompletionStatus);
    }

    [Fact]
    public async Task StreamChatAsync_Unenumerated_DoesNotAcquireResources()
    {
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(Ndjson("{\"done\":true,\"done_reason\":\"stop\"}")));
        var p = new OllamaChatProvider(new OllamaOptions(), h, false);

        var enumerable = p.StreamChatAsync(Request());
        Assert.Equal(0, p.ActiveOperationCount);

        p.Dispose();
        Assert.True(p.ResourcesDisposed);
        Assert.NotNull(enumerable);
    }

    [Fact]
    public void StreamChatAsync_RejectsInvalidRequestBeforeAcquiring()
    {
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new { })));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);

        var ex = Assert.Throws<AiProviderException>(() => p.StreamChatAsync(new ChatRequest { Messages = [] }));
        Assert.Equal(AiProviderErrorCategory.InvalidRequest, ex.Category);
        Assert.Equal(0, p.ActiveOperationCount);
    }

    [Fact]
    public async Task StreamChatAsync_HoldsAdmissionUntilEnumerationCompletes()
    {
        var stream = new GatedReadStream();
        stream.Write("{\"message\":{\"role\":\"assistant\",\"content\":\"a\"},\"done\":false}\n");
        var h = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(stream)
        }));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, true);

        var e = p.StreamChatAsync(Request()).GetAsyncEnumerator();
        Assert.True(await e.MoveNextAsync());
        Assert.Equal(1, p.ActiveOperationCount);

        stream.Write("{\"done\":true,\"done_reason\":\"stop\"}\n");
        stream.Complete();
        while (await e.MoveNextAsync())
        {
        }

        await e.DisposeAsync();
        Assert.Equal(0, p.ActiveOperationCount);
    }
}
