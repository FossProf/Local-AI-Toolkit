using System.Net;
using System.Text;
using LocalAI.Core.Models;
using Xunit;

namespace LocalAI.Providers.Ollama.Tests;

public class OllamaChatProviderS3Tests
{
    [Fact]
    public void Constructor_RejectsInvalidConfiguration()
    {
        var h = new StubHttpMessageHandler((r, ct) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new { })));
        var ex = Assert.Throws<AiProviderException>(() => new OllamaChatProvider(new OllamaOptions { MaxConcurrency = 0 }, h, false));
        Assert.Equal(AiProviderErrorCategory.InvalidConfiguration, ex.Category);

        ex = Assert.Throws<AiProviderException>(() => new OllamaChatProvider(new OllamaOptions { DefaultModel = " " }, h, false));
        Assert.Equal(AiProviderErrorCategory.InvalidConfiguration, ex.Category);

        ex = Assert.Throws<AiProviderException>(() => new OllamaChatProvider(new OllamaOptions { InferenceTimeout = TimeSpan.Zero }, h, false));
        Assert.Equal(AiProviderErrorCategory.InvalidConfiguration, ex.Category);

        ex = Assert.Throws<AiProviderException>(() => new OllamaChatProvider(new OllamaOptions { HealthTimeout = TimeSpan.FromSeconds(-1) }, h, false));
        Assert.Equal(AiProviderErrorCategory.InvalidConfiguration, ex.Category);

        ex = Assert.Throws<AiProviderException>(() => new OllamaChatProvider(new OllamaOptions { Defaults = new OllamaOptions.ChatRequestDefaults { Temperature = 3 } }, h, false));
        Assert.Equal(AiProviderErrorCategory.InvalidConfiguration, ex.Category);
    }

    [Fact]
    public async Task SendChatAsync_RejectsInvalidRequestBeforeNetwork()
    {
        var called = false;
        var h = new StubHttpMessageHandler((r, ct) => { called = true; return Task.FromResult(StubHttpMessageHandler.JsonResponse(new { })); });
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => p.SendChatAsync(new ChatRequest { Messages = [] }));
        Assert.Equal(AiProviderErrorCategory.InvalidRequest, ex.Category);
        Assert.False(called);

        ex = await Assert.ThrowsAsync<AiProviderException>(() => p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")], Options = new ChatRequestOptions { ContextWindow = 0 } }));
        Assert.Equal(AiProviderErrorCategory.InvalidRequest, ex.Category);
        Assert.False(called);
    }

    [Fact]
    public async Task CheckHealthAsync_ReportsReadyAndModelMissing()
    {
        var h = new StubHttpMessageHandler((req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/version")
                return Task.FromResult(StubHttpMessageHandler.JsonResponse(new { version = "0.40.21" }));
            return Task.FromResult(StubHttpMessageHandler.JsonResponse(new { models = new[] { new { name = "qwen2.5:7b" } } }));
        });
        using var p = new OllamaChatProvider(new OllamaOptions { DefaultModel = "qwen2.5:7b" }, h, false);
        var status = await p.CheckHealthAsync();
        Assert.True(status.IsReachable);
        Assert.True(status.IsModelAvailable);
        Assert.True(status.IsReady);
        Assert.Equal("0.40.21", status.ProviderVersion);

        using var p2 = new OllamaChatProvider(new OllamaOptions { DefaultModel = "missing:model" }, h, false);
        var missing = await p2.CheckHealthAsync();
        Assert.True(missing.IsReachable);
        Assert.False(missing.IsModelAvailable);
        Assert.False(missing.IsReady);
        Assert.Contains("not available", missing.Message);
    }

    [Fact]
    public async Task CheckHealthAsync_UnavailableEndpoint_Classified()
    {
        var h = new StubHttpMessageHandler((req, ct) => throw new HttpRequestException("connect failed", new System.Net.Sockets.SocketException(10061)));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);
        var status = await p.CheckHealthAsync();
        Assert.False(status.IsReachable);
        Assert.False(status.IsReady);
        Assert.Equal(nameof(AiProviderErrorCategory.RuntimeUnavailable), status.ErrorCategory);
    }

    [Fact]
    public async Task SendChatAsync_ModelUnavailable_IsClassified()
    {
        var h = new StubHttpMessageHandler((req, ct) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new { error = "model not found" }, HttpStatusCode.NotFound)));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => p.SendChatAsync(new ChatRequest { Model = "nope:latest", Messages = [ChatMessage.User("hi")] }));
        Assert.Equal(AiProviderErrorCategory.ModelUnavailable, ex.Category);
        Assert.Equal(404, ex.HttpStatusCode);
    }

    [Fact]
    public async Task SendChatAsync_TimeoutDuringInference_IsClassified()
    {
        var h = new StubHttpMessageHandler(async (req, ct) => { await Task.Delay(5000, ct); return StubHttpMessageHandler.JsonResponse(new { }); });
        using var p = new OllamaChatProvider(new OllamaOptions { InferenceTimeout = TimeSpan.FromMilliseconds(50) }, h, false);
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] }));
        Assert.Equal(AiProviderErrorCategory.Timeout, ex.Category);
        Assert.True(ex.IsTransient);
    }

    [Fact]
    public async Task SendChatAsync_TimeoutWhileQueued_IncludesQueueWait()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var chatCalls = 0;
        var h = new StubHttpMessageHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath.EndsWith("/api/tags", StringComparison.Ordinal))
            {
                started.TrySetResult(true);
                await release.Task.WaitAsync(ct);
                return StubHttpMessageHandler.JsonResponse(new { models = Array.Empty<object>() });
            }
            Interlocked.Increment(ref chatCalls);
            return StubHttpMessageHandler.JsonResponse(new { model = "qwen2.5:7b", message = new { role = "assistant", content = "ok" }, done = true, done_reason = "stop" });
        });
        using var p = new OllamaChatProvider(new OllamaOptions { MaxConcurrency = 1, InferenceTimeout = TimeSpan.FromMilliseconds(300), HealthTimeout = TimeSpan.FromSeconds(30) }, h, false);
        var holder = p.ListModelsAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("queued")] }));
        sw.Stop();
        Assert.Equal(AiProviderErrorCategory.Timeout, ex.Category);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"queued request should time out via its own deadline, elapsed {sw.Elapsed}");
        Assert.Equal(0, Volatile.Read(ref chatCalls));
        release.TrySetResult(true);
        await holder;
    }

    [Fact]
    public async Task CallerCancellation_TakesPrecedence_OverDeadline()
    {
        var h = new StubHttpMessageHandler(async (req, ct) => { await Task.Delay(5000, ct); return StubHttpMessageHandler.JsonResponse(new { }); });
        using var p = new OllamaChatProvider(new OllamaOptions { InferenceTimeout = TimeSpan.FromSeconds(30) }, h, false);
        using var cts = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] }, cts.Token));
    }

    [Fact]
    public async Task Provider_Recovers_AfterFailedRequest()
    {
        var calls = 0;
        var h = new StubHttpMessageHandler((req, ct) =>
        {
            calls++;
            if (calls == 1) throw new HttpRequestException("temporary");
            return Task.FromResult(StubHttpMessageHandler.JsonResponse(new { model = "qwen2.5:7b", message = new { role = "assistant", content = "ok" }, done = true, done_reason = "stop" }));
        });
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] }));
        Assert.True(ex.IsTransient);
        var r = await p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] });
        Assert.Equal("ok", r.Content);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Dispose_DuringActiveRequest_RejectsNewAndUnblocks()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var h = new StubHttpMessageHandler(async (req, ct) =>
        {
            started.TrySetResult(true);
            await release.Task.WaitAsync(ct);
            return StubHttpMessageHandler.JsonResponse(new { model = "qwen2.5:7b", message = new { role = "assistant", content = "ok" }, done = true, done_reason = "stop" });
        });
        var p = new OllamaChatProvider(new OllamaOptions(), h, false);
        var active = p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        p.Dispose();

        var ex = await Assert.ThrowsAnyAsync<Exception>(async () => await active);
        Assert.True(ex is OperationCanceledException || (ex is AiProviderException ape && ape.Category == AiProviderErrorCategory.Disposed));

        var ex2 = await Assert.ThrowsAsync<AiProviderException>(() => p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("after")] }));
        Assert.Equal(AiProviderErrorCategory.Disposed, ex2.Category);
        release.TrySetResult(true);
    }

    [Fact]
    public async Task Dispose_DuringQueuedRequest_RejectsQueued()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var h = new StubHttpMessageHandler(async (req, ct) =>
        {
            var body = req.Content is null ? "" : await req.Content.ReadAsStringAsync(ct);
            if (body.Contains("\"first\""))
            {
                started.TrySetResult(true);
                await release.Task.WaitAsync(ct);
            }
            return StubHttpMessageHandler.JsonResponse(new { model = "qwen2.5:7b", message = new { role = "assistant", content = "ok" }, done = true, done_reason = "stop" });
        });
        var p = new OllamaChatProvider(new OllamaOptions { MaxConcurrency = 1 }, h, false);
        var first = p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("first")] });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var queued = p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("second")] });
        await Task.Delay(30);
        p.Dispose();

        var ex = await Assert.ThrowsAnyAsync<Exception>(async () => await queued);
        Assert.True(ex is OperationCanceledException || (ex is AiProviderException ape && (ape.Category == AiProviderErrorCategory.Disposed || ape.Category == AiProviderErrorCategory.Cancelled || ape.Category == AiProviderErrorCategory.Timeout)));

        var ex2 = await Assert.ThrowsAsync<AiProviderException>(() => p.ListModelsAsync());
        Assert.Equal(AiProviderErrorCategory.Disposed, ex2.Category);
        release.TrySetResult(true);
        try { await first; } catch { }
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        var h = new StubHttpMessageHandler((req, ct) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new { })));
        var p = new OllamaChatProvider(new OllamaOptions(), h, false);
        p.Dispose();
        p.Dispose();
    }

    [Fact]
    public async Task CheckHealthAsync_RejectsRedirect()
    {
        var h = new StubHttpMessageHandler((req, ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect)
        {
            Headers = { Location = new Uri("http://127.0.0.1:11435/api/version") }
        }));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);
        var status = await p.CheckHealthAsync();
        Assert.False(status.IsReady);
        Assert.Equal(nameof(AiProviderErrorCategory.ProviderRejected), status.ErrorCategory);
    }
}
