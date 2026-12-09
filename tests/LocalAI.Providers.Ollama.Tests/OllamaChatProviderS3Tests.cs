using System.Net;
using System.Text;
using System.Text.Json;
using LocalAI.Core.Models;
using Xunit;

namespace LocalAI.Providers.Ollama.Tests;

public class OllamaChatProviderS3Tests
{
    [Fact]
    public void DefaultOptions_ExposeDevelopmentDefaultsAndRevisedDeadline()
    {
        var options = OllamaOptions.Default;
        Assert.Equal(new Uri("http://127.0.0.1:11434"), options.Endpoint);
        Assert.Equal("qwen2.5:7b", options.DefaultModel);
        Assert.Equal(1, options.MaxConcurrency);
        Assert.Equal(TimeSpan.FromSeconds(600), options.InferenceTimeout);
        Assert.Equal(TimeSpan.FromSeconds(10), options.HealthTimeout);
        Assert.Equal(0.1, options.Defaults.Temperature);
        Assert.Equal(4096, options.Defaults.ContextWindow);
        Assert.Equal(2048, options.Defaults.MaxOutputTokens);
        Assert.Equal(TimeSpan.FromMinutes(15), options.Defaults.KeepAlive);
    }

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
        Assert.Equal(true, status.IsModelAvailable);
        Assert.True(status.IsReady);
        Assert.Equal("0.40.21", status.ProviderVersion);
        Assert.Null(status.ErrorCategory);

        using var p2 = new OllamaChatProvider(new OllamaOptions { DefaultModel = "missing:model" }, h, false);
        var missing = await p2.CheckHealthAsync();
        Assert.True(missing.IsReachable);
        Assert.Equal(false, missing.IsModelAvailable);
        Assert.False(missing.IsReady);
        Assert.Contains("not available", missing.Message);
        Assert.Equal(AiProviderErrorCategory.ModelUnavailable, missing.ErrorCategory);
    }

    [Fact]
    public async Task CheckHealthAsync_ModelDiscoveryFailure_PreservesReachability()
    {
        var h = new StubHttpMessageHandler((req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/version")
                return Task.FromResult(StubHttpMessageHandler.JsonResponse(new { version = "0.40.21" }));
            return Task.FromResult(StubHttpMessageHandler.JsonResponse(new { error = "boom" }, HttpStatusCode.InternalServerError));
        });
        using var p = new OllamaChatProvider(new OllamaOptions { DefaultModel = "qwen2.5:7b" }, h, false);
        var status = await p.CheckHealthAsync();
        Assert.True(status.IsReachable);
        Assert.Null(status.IsModelAvailable);
        Assert.False(status.IsReady);
        Assert.Equal("0.40.21", status.ProviderVersion);
        Assert.Equal(AiProviderErrorCategory.RuntimeUnavailable, status.ErrorCategory);
        Assert.Contains("inventory", status.Message);
    }

    [Fact]
    public async Task CheckHealthAsync_MalformedVersion_DoesNotEstablishIdentity()
    {
        var h = new StubHttpMessageHandler((req, ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("not-json", Encoding.UTF8, "application/json")
        }));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);
        var status = await p.CheckHealthAsync();
        Assert.True(status.IsReachable);
        Assert.Null(status.ProviderVersion);
        Assert.Null(status.IsModelAvailable);
        Assert.False(status.IsReady);
        Assert.Equal(AiProviderErrorCategory.MalformedResponse, status.ErrorCategory);
    }

    [Fact]
    public async Task CheckHealthAsync_DeadlineBeforeReachability_ReturnsUnreachableTimeout()
    {
        var h = new StubHttpMessageHandler(async (req, ct) => { await Task.Delay(5000, ct); return StubHttpMessageHandler.JsonResponse(new { version = "0.40.21" }); });
        using var p = new OllamaChatProvider(new OllamaOptions { HealthTimeout = TimeSpan.FromMilliseconds(50) }, h, false);
        var status = await p.CheckHealthAsync();
        Assert.False(status.IsReachable);
        Assert.False(status.IsReady);
        Assert.Null(status.IsModelAvailable);
        Assert.Equal(AiProviderErrorCategory.Timeout, status.ErrorCategory);
    }

    [Fact]
    public async Task CheckHealthAsync_CallerCancellation_Throws()
    {
        var h = new StubHttpMessageHandler(async (req, ct) => { await Task.Delay(5000, ct); return StubHttpMessageHandler.JsonResponse(new { version = "0.40.21" }); });
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => p.CheckHealthAsync(cts.Token));
    }

    [Fact]
    public async Task CheckHealthAsync_UnavailableEndpoint_Classified()
    {
        var h = new StubHttpMessageHandler((req, ct) => throw new HttpRequestException("connect failed", new System.Net.Sockets.SocketException(10061)));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false);
        var status = await p.CheckHealthAsync();
        Assert.False(status.IsReachable);
        Assert.False(status.IsReady);
        Assert.Equal(AiProviderErrorCategory.RuntimeUnavailable, status.ErrorCategory);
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
    public async Task CallerCancellation_TakesPrecedence_OverDisposal()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var h = new StubHttpMessageHandler(async (req, ct) =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return StubHttpMessageHandler.JsonResponse(new { });
        });
        var p = new OllamaChatProvider(new OllamaOptions { InferenceTimeout = TimeSpan.FromSeconds(30) }, h, false);
        using var cts = new CancellationTokenSource();
        var active = p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] }, cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        cts.Cancel();
        p.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => active);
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
        var h = new StubHttpMessageHandler(async (req, ct) =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return StubHttpMessageHandler.JsonResponse(new { });
        });
        var p = new OllamaChatProvider(new OllamaOptions(), h, false);
        var active = p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        p.Dispose();

        var ex = await Assert.ThrowsAsync<AiProviderException>(async () => await active);
        Assert.Equal(AiProviderErrorCategory.Disposed, ex.Category);

        var ex2 = await Assert.ThrowsAsync<AiProviderException>(() => p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("after")] }));
        Assert.Equal(AiProviderErrorCategory.Disposed, ex2.Category);
        Assert.True(p.ResourcesDisposed);
    }

    [Fact]
    public async Task Dispose_DuringQueuedRequest_RejectsQueued()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var h = new StubHttpMessageHandler(async (req, ct) =>
        {
            var body = req.Content is null ? "" : await req.Content.ReadAsStringAsync(ct);
            if (body.Contains("\"first\""))
            {
                started.TrySetResult(true);
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            return StubHttpMessageHandler.JsonResponse(new { model = "qwen2.5:7b", message = new { role = "assistant", content = "ok" }, done = true, done_reason = "stop" });
        });
        var p = new OllamaChatProvider(new OllamaOptions { MaxConcurrency = 1 }, h, false);
        var first = p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("first")] });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var queued = p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("second")] });
        Assert.Equal(2, p.ActiveOperationCount);

        p.Dispose();

        var ex = await Assert.ThrowsAsync<AiProviderException>(async () => await queued);
        Assert.Equal(AiProviderErrorCategory.Disposed, ex.Category);

        var exFirst = await Assert.ThrowsAsync<AiProviderException>(async () => await first);
        Assert.Equal(AiProviderErrorCategory.Disposed, exFirst.Category);

        var ex2 = await Assert.ThrowsAsync<AiProviderException>(() => p.ListModelsAsync());
        Assert.Equal(AiProviderErrorCategory.Disposed, ex2.Category);
    }

    [Fact]
    public async Task Dispose_RejectsAllConcurrentAdmissions()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var h = new StubHttpMessageHandler(async (req, ct) =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return StubHttpMessageHandler.JsonResponse(new { });
        });
        var p = new OllamaChatProvider(new OllamaOptions { MaxConcurrency = 1 }, h, false);
        var active = p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var queued = Enumerable.Range(0, 4)
            .Select(i => p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User($"q{i}")] }))
            .ToArray();
        Assert.Equal(5, p.ActiveOperationCount);

        p.Dispose();

        foreach (var op in queued.Append(active))
        {
            var ex = await Assert.ThrowsAsync<AiProviderException>(async () => await op);
            Assert.Equal(AiProviderErrorCategory.Disposed, ex.Category);
        }

        Assert.Equal(0, p.ActiveOperationCount);
        Assert.True(p.ResourcesDisposed);
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        var h = new StubHttpMessageHandler((req, ct) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new { })));
        var p = new OllamaChatProvider(new OllamaOptions(), h, false);
        p.Dispose();
        p.Dispose();
        Assert.True(p.ResourcesDisposed);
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
        Assert.Equal(AiProviderErrorCategory.ProviderRejected, status.ErrorCategory);
    }

    [Fact]
    public async Task SendChatAsync_Diagnostics_Distinguish_Completion_Outcomes()
    {
        (string DoneReason, string ExpectedOutcome, ChatCompletionStatus ExpectedStatus)[] cases =
        [
            ("stop", "completed", ChatCompletionStatus.Completed),
            ("length", "length-limited", ChatCompletionStatus.LengthLimited),
            ("content_filter", "failed", ChatCompletionStatus.Failed),
        ];

        foreach (var c in cases)
        {
            var sink = new List<ProviderOperationDiagnostic>();
            var h = new StubHttpMessageHandler((req, ct) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new
            {
                model = "qwen2.5:7b",
                message = new { role = "assistant", content = "ok" },
                done = true,
                done_reason = c.DoneReason
            })));
            using var p = new OllamaChatProvider(new OllamaOptions(), h, false, sink.Add);
            await p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] });

            var diag = Assert.Single(sink);
            Assert.Equal(c.ExpectedOutcome, diag.Outcome);
            Assert.Equal(c.ExpectedStatus, diag.CompletionStatus);
            Assert.Null(diag.ErrorCategory);
        }
    }

    [Fact]
    public async Task SendChatAsync_Diagnostics_Classify_TransportError()
    {
        var sink = new List<ProviderOperationDiagnostic>();
        var h = new StubHttpMessageHandler((req, ct) => throw new HttpRequestException("connect failed", new System.Net.Sockets.SocketException(10061)));
        using var p = new OllamaChatProvider(new OllamaOptions(), h, false, sink.Add);
        await Assert.ThrowsAsync<AiProviderException>(() => p.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] }));

        var diag = Assert.Single(sink);
        Assert.Equal("error", diag.Outcome);
        Assert.Equal(AiProviderErrorCategory.RuntimeUnavailable, diag.ErrorCategory);
        Assert.Null(diag.CompletionStatus);
    }

    [Fact]
    public void DiagnosticAndHealthEnums_Serialize_As_Strings()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var diag = new ProviderOperationDiagnostic
        {
            CorrelationId = "c",
            Operation = "chat",
            Outcome = "completed",
            ErrorCategory = AiProviderErrorCategory.Timeout,
            CompletionStatus = ChatCompletionStatus.LengthLimited
        };
        var diagJson = JsonSerializer.Serialize(diag, options);
        Assert.Contains("\"errorCategory\":\"Timeout\"", diagJson);
        Assert.Contains("\"completionStatus\":\"LengthLimited\"", diagJson);

        var health = new ProviderHealthStatus
        {
            ProviderId = "ollama",
            IsReachable = true,
            IsReady = false,
            ErrorCategory = AiProviderErrorCategory.ModelUnavailable
        };
        var healthJson = JsonSerializer.Serialize(health, options);
        Assert.Contains("\"errorCategory\":\"ModelUnavailable\"", healthJson);
    }
}
