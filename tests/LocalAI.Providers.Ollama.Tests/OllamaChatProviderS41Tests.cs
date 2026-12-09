using System.Net;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Models;
using Xunit;

namespace LocalAI.Providers.Ollama.Tests;

public class OllamaChatProviderS41Tests
{
    private static ChatRequest Request(string content = "hi") => new() { Messages = [ChatMessage.User(content)] };

    private static StubHttpMessageHandler GatedHandler(GatedReadStream stream)
        => new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(stream)
        }));

    [Fact]
    public async Task StreamChatAsync_EnumerationOnlyCancellation_IsHonored()
    {
        var sink = new List<ProviderOperationDiagnostic>();
        var stream = new GatedReadStream();
        stream.Write("{\"message\":{\"role\":\"assistant\",\"content\":\"partial\"},\"done\":false}\n");
        using var p = new OllamaChatProvider(
            new OllamaOptions { InferenceTimeout = TimeSpan.FromSeconds(30) },
            GatedHandler(stream),
            true,
            sink.Add);
        using var cts = new CancellationTokenSource();

        await using var e = p.StreamChatAsync(Request()).WithCancellation(cts.Token).GetAsyncEnumerator();
        Assert.True(await e.MoveNextAsync());
        var pending = e.MoveNextAsync();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);

        var diagnostic = Assert.Single(sink);
        Assert.Equal("cancelled", diagnostic.Outcome);
        Assert.Equal(AiProviderErrorCategory.Cancelled, diagnostic.ErrorCategory);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StreamChatAsync_CombinedCancellationTokens_AreHonored(bool cancelMethodToken)
    {
        var stream = new GatedReadStream();
        stream.Write("{\"message\":{\"role\":\"assistant\",\"content\":\"partial\"},\"done\":false}\n");
        using var p = new OllamaChatProvider(
            new OllamaOptions { InferenceTimeout = TimeSpan.FromSeconds(30) },
            GatedHandler(stream),
            true);
        using var methodCts = new CancellationTokenSource();
        using var enumeratorCts = new CancellationTokenSource();

        await using var e = p.StreamChatAsync(Request(), methodCts.Token).GetAsyncEnumerator(enumeratorCts.Token);
        Assert.True(await e.MoveNextAsync());
        var pending = e.MoveNextAsync();

        if (cancelMethodToken)
        {
            methodCts.Cancel();
        }
        else
        {
            enumeratorCts.Cancel();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
    }

    [Fact]
    public async Task StreamChatAsync_PreCanceledCaller_WinsOverDeadline()
    {
        var sink = new List<ProviderOperationDiagnostic>();
        var h = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse(new { })));
        using var p = new OllamaChatProvider(
            new OllamaOptions { InferenceTimeout = TimeSpan.FromMilliseconds(1) },
            h,
            false,
            sink.Add);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in p.StreamChatAsync(Request(), cts.Token))
            {
            }
        });

        var diagnostic = Assert.Single(sink);
        Assert.Equal("cancelled", diagnostic.Outcome);
        Assert.Equal(AiProviderErrorCategory.Cancelled, diagnostic.ErrorCategory);
    }

    [Fact]
    public void Dispose_DoesNotDisposeOwnedCtsWhileCancellationSignalingRuns()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var h = new StubHttpMessageHandler(async (_, ct) =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return StubHttpMessageHandler.JsonResponse(new { models = Array.Empty<object>() });
        });
        var p = new OllamaChatProvider(
            new OllamaOptions { InferenceTimeout = TimeSpan.FromSeconds(30) },
            h,
            false);

        var callbackCount = 0;
        var observedActive = -1;
        var observedDisposedDuringSignaling = true;
        using var registration = p.DisposalToken.Register(() =>
        {
            callbackCount++;
            SpinWait.SpinUntil(() => p.ActiveOperationCount == 0, TimeSpan.FromSeconds(5));
            observedActive = p.ActiveOperationCount;
            observedDisposedDuringSignaling = p.ResourcesDisposed;
        });

        var operation = p.ListModelsAsync();
        Assert.True(started.Task.Wait(TimeSpan.FromSeconds(5)));

        p.Dispose();
        p.Dispose();

        Assert.Equal(1, callbackCount);
        Assert.Equal(0, observedActive);
        Assert.False(observedDisposedDuringSignaling);
        Assert.True(p.ResourcesDisposed);
        Assert.Equal(0, p.ActiveOperationCount);
        var ex = Assert.Throws<AiProviderException>(() => operation.GetAwaiter().GetResult());
        Assert.Equal(AiProviderErrorCategory.Disposed, ex.Category);
    }
}
