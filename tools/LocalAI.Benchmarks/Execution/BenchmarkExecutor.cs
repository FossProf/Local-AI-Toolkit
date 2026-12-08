using System.Diagnostics;
using LocalAI.Benchmarks.Evaluation;
using LocalAI.Benchmarks.Model;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Models;

namespace LocalAI.Benchmarks.Execution;

public sealed class BenchmarkExecutor
{
    private readonly IChatProvider _provider;
    private readonly ResponseEvaluator _evaluator;

    public BenchmarkExecutor(IChatProvider provider, ResponseEvaluator? evaluator = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _evaluator = evaluator ?? new ResponseEvaluator();
    }

    public async Task<IReadOnlyList<BenchmarkRunResult>> ExecuteAsync(
        BenchmarkFixtureManifest manifest,
        BenchmarkRunConfig config,
        Func<string, CancellationToken, Task<ResidencyState>>? residencyProbe,
        Func<string, CancellationToken, Task<ColdStateResult>>? coldPreparer,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        var results = new List<BenchmarkRunResult>();
        await ExecuteIntoAsync(results, manifest, config, residencyProbe, coldPreparer, log, cancellationToken).ConfigureAwait(false);
        return results;
    }

    public async Task ExecuteIntoAsync(
        List<BenchmarkRunResult> results,
        BenchmarkFixtureManifest manifest,
        BenchmarkRunConfig config,
        Func<string, CancellationToken, Task<ResidencyState>>? residencyProbe,
        Func<string, CancellationToken, Task<ColdStateResult>>? coldPreparer,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteIntoCoreAsync(results, manifest, config, residencyProbe, coldPreparer, log, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (results.Count > 0)
            {
                throw new BenchmarkExecutionException(results, cancellationToken.IsCancellationRequested, ex);
            }
            throw;
        }
    }

    private async Task ExecuteIntoCoreAsync(
        List<BenchmarkRunResult> results,
        BenchmarkFixtureManifest manifest,
        BenchmarkRunConfig config,
        Func<string, CancellationToken, Task<ResidencyState>>? residencyProbe,
        Func<string, CancellationToken, Task<ColdStateResult>>? coldPreparer,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        var selectedCases = manifest.Cases
            .Where(c => config.CaseIds is null || config.CaseIds.Count == 0 || config.CaseIds.Contains(c.Id, StringComparer.OrdinalIgnoreCase))
            .ToList();

        if (selectedCases.Count == 0)
        {
            throw new InvalidOperationException("No benchmark cases matched the requested selection.");
        }

        var modes = new List<RunMode>();
        if (config.Warm)
        {
            modes.Add(RunMode.Warm);
        }
        if (config.Cold)
        {
            modes.Add(RunMode.Cold);
        }
        if (modes.Count == 0)
        {
            modes.Add(RunMode.Warm);
        }

        foreach (var model in config.Models)
        {
            foreach (var mode in modes)
            {
                var supportedCases = selectedCases.Where(c => !c.Unsupported).ToList();
                var hasSupported = supportedCases.Count > 0;

                if (mode == RunMode.Warm && config.WarmupRuns > 0 && hasSupported)
                {
                    var warmupCase = supportedCases[0];
                    for (var w = 0; w < config.WarmupRuns; w++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        log?.Invoke($"warmup model={model} case={warmupCase.Id} {w + 1}/{config.WarmupRuns}");
                        var residency = await ObserveResidencyAsync(model, mode, residencyProbe, coldPreparer, log, cancellationToken).ConfigureAwait(false);
                        var warmup = await SendOneAsync(warmupCase, model, manifest, config, mode, residency, -1, cancellationToken, isWarmup: true).ConfigureAwait(false);
                        results.Add(warmup);
                        if (warmup.Cancelled || cancellationToken.IsCancellationRequested)
                        {
                            throw new OperationCanceledException(cancellationToken);
                        }
                    }
                }

                foreach (var testCase in selectedCases)
                {
                    if (testCase.Unsupported)
                    {
                        results.Add(CreateUnsupportedResult(testCase, model, manifest, config, mode));
                        continue;
                    }

                    for (var rep = 1; rep <= config.Repetitions; rep++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var residency = await ObserveResidencyAsync(model, mode, residencyProbe, coldPreparer, log, cancellationToken).ConfigureAwait(false);
                        log?.Invoke($"run mode={mode.ToString().ToLowerInvariant()} model={model} case={testCase.Id} rep={rep}/{config.Repetitions} observed={residency.ObservedState}");
                        results.Add(await SendOneAsync(testCase, model, manifest, config, mode, residency, rep, cancellationToken, isWarmup: false).ConfigureAwait(false));
                        if (cancellationToken.IsCancellationRequested)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                        }
                    }
                }
            }
        }
    }

    private static async Task<ResidencyState> ObserveResidencyAsync(
        string model,
        RunMode mode,
        Func<string, CancellationToken, Task<ResidencyState>>? residencyProbe,
        Func<string, CancellationToken, Task<ColdStateResult>>? coldPreparer,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        if (mode == RunMode.Cold)
        {
            if (coldPreparer is null)
            {
                return new ResidencyState("cold", "unknown", "cold requested but no diagnostics available");
            }

            var cold = await coldPreparer(model, cancellationToken).ConfigureAwait(false);
            return new ResidencyState("cold", cold.State, cold.Note);
        }

        if (residencyProbe is null)
        {
            return new ResidencyState("warm", "unknown", "no runtime residency diagnostics available");
        }

        var observed = await residencyProbe(model, cancellationToken).ConfigureAwait(false);
        log?.Invoke($"residency model={model} mode=warm observed={observed.ObservedState} evidence={observed.Evidence ?? "n/a"}");
        return observed with { RequestedMode = "warm" };
    }

    private async Task<BenchmarkRunResult> SendOneAsync(
        BenchmarkCase testCase,
        string model,
        BenchmarkFixtureManifest manifest,
        BenchmarkRunConfig config,
        RunMode mode,
        ResidencyState residency,
        int repetition,
        CancellationToken cancellationToken,
        bool isWarmup)
    {
        var request = new ChatRequest
        {
            Model = model,
            Messages = BuildMessages(testCase),
            Options = new ChatRequestOptions
            {
                Temperature = config.Temperature,
                ContextWindow = config.ContextWindow,
                MaxOutputTokens = testCase.MaxOutputTokens ?? config.MaxOutputTokens,
                KeepAlive = ParseKeepAlive(config.KeepAlive)
            }
        };

        var sw = Stopwatch.StartNew();
        ChatResponse? response = null;
        Exception? error = null;
        bool cancelled = false;
        bool timedOut = false;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(config.TimeoutSeconds));
        try
        {
            response = await _provider.SendChatAsync(request, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            timedOut = true;
            cancelled = true;
            error = new TimeoutException($"Request exceeded timeout of {config.TimeoutSeconds}s.", ex);
        }
        catch (OperationCanceledException ex)
        {
            cancelled = true;
            error = ex;
        }
        catch (LocalAI.Core.Models.AiProviderException ex) when (ex.Category == LocalAI.Core.Models.AiProviderErrorCategory.Cancelled && cancellationToken.IsCancellationRequested)
        {
            cancelled = true;
            error = ex;
        }
        catch (LocalAI.Core.Models.AiProviderException ex) when (ex.Category == LocalAI.Core.Models.AiProviderErrorCategory.Timeout)
        {
            timedOut = true;
            cancelled = true;
            error = new TimeoutException(ex.Message, ex);
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            sw.Stop();
        }

        var transportSuccess = error is null && response is not null;
        var validations = transportSuccess
            ? _evaluator.Evaluate(testCase, response, transportSuccess: true, error: null)
            : CreateUnevaluatedValidations(testCase, error, cancelled, timedOut);

        var generationCompleted = response?.Status == ChatCompletionStatus.Completed;
        var automatedPassed = transportSuccess ? ResponseEvaluator.IsAutomatedValidationPassed(validations) : null;
        var manualReviewRequired = testCase.RequiresManualReview || validations.Any(v => v.Status == ValidationStatus.ManualReviewRequired);
        var infrastructureFailure = !transportSuccess && !cancelled && !timedOut;

        var disposition = ResolveDisposition(testCase, transportSuccess, cancelled, timedOut, infrastructureFailure, automatedPassed, manualReviewRequired);

        return new BenchmarkRunResult
        {
            RunId = "",
            CaseId = testCase.Id,
            Category = testCase.Category,
            Model = model,
            Provider = config.Provider,
            TimestampUtc = DateTimeOffset.UtcNow,
            FixtureVersion = manifest.SchemaVersion,
            Suite = manifest.Suite,
            Repetition = repetition,
            Mode = mode,
            RequestedMode = residency.RequestedMode,
            ObservedResidencyState = residency.ObservedState,
            ResidencyEvidence = residency.Evidence,
            EffectiveConfig = new BenchmarkEffectiveConfig
            {
                Endpoint = config.Endpoint,
                Temperature = config.Temperature,
                ContextWindow = config.ContextWindow,
                MaxOutputTokens = testCase.MaxOutputTokens ?? config.MaxOutputTokens,
                KeepAlive = config.KeepAlive,
                Concurrency = 1
            },
            TransportSuccess = transportSuccess,
            GenerationCompleted = generationCompleted,
            CompletionStatus = response?.Status.ToString(),
            FinishReason = response?.FinishReason,
            WallClockMs = sw.Elapsed.TotalMilliseconds,
            ProviderTotalMs = response?.Timing?.TotalDuration?.TotalMilliseconds,
            LoadMs = response?.Timing?.LoadDuration?.TotalMilliseconds,
            PromptEvalMs = response?.Timing?.PromptEvalDuration?.TotalMilliseconds,
            EvalMs = response?.Timing?.EvalDuration?.TotalMilliseconds,
            PromptTokens = response?.Usage?.PromptTokenCount,
            CompletionTokens = response?.Usage?.CompletionTokenCount,
            TokensPerSecond = ComputeTokensPerSecond(response),
            Content = response?.Content,
            ReasoningContent = response?.ReasoningContent,
            Validations = validations,
            AutomatedValidationPassed = automatedPassed,
            TaskValidationPassed = transportSuccess ? automatedPassed : null,
            TaskDisposition = disposition,
            ManualReviewRequired = manualReviewRequired,
            Unsupported = false,
            InfrastructureFailure = infrastructureFailure,
            IsWarmup = isWarmup,
            Error = error?.Message,
            Cancelled = cancelled,
            TimedOut = timedOut
        };
    }

    private static IReadOnlyList<CaseValidationResult> CreateUnevaluatedValidations(BenchmarkCase testCase, Exception? error, bool cancelled, bool timedOut)
    {
        var details = error?.Message ?? "No response.";
        var status = ValidationStatus.NotApplicable;
        var check = "unevaluated";
        if (timedOut)
        {
            check = "timeout";
            details = error?.Message ?? "Request timed out.";
        }
        else if (cancelled)
        {
            check = "cancelled";
            details = error?.Message ?? "Request cancelled.";
        }
        else
        {
            check = "infrastructure_failure";
            details = error?.Message ?? "Infrastructure failure.";
        }

        var list = new List<CaseValidationResult>
        {
            new() { CheckName = check, Status = status, Details = details }
        };
        if (testCase.RequiresManualReview)
        {
            list.Add(new CaseValidationResult { CheckName = "manual_review", Status = ValidationStatus.ManualReviewRequired, Details = testCase.Notes ?? "Manual review required; not evaluated due to execution failure." });
        }
        return list;
    }

    private static TaskDisposition ResolveDisposition(
        BenchmarkCase testCase,
        bool transportSuccess,
        bool cancelled,
        bool timedOut,
        bool infrastructureFailure,
        bool? automatedPassed,
        bool manualReviewRequired)
    {
        if (testCase.Unsupported)
        {
            return TaskDisposition.Unsupported;
        }
        if (timedOut)
        {
            return TaskDisposition.TimedOut;
        }
        if (cancelled)
        {
            return TaskDisposition.Cancelled;
        }
        if (infrastructureFailure || !transportSuccess)
        {
            return TaskDisposition.InfrastructureFailure;
        }
        if (manualReviewRequired)
        {
            return TaskDisposition.ManualReviewRequired;
        }
        if (automatedPassed is null)
        {
            return TaskDisposition.Unevaluated;
        }
        return automatedPassed.Value ? TaskDisposition.Passed : TaskDisposition.Failed;
    }

    private static BenchmarkRunResult CreateUnsupportedResult(
        BenchmarkCase testCase,
        string model,
        BenchmarkFixtureManifest manifest,
        BenchmarkRunConfig config,
        RunMode mode)
    {
        return new BenchmarkRunResult
        {
            RunId = "",
            CaseId = testCase.Id,
            Category = testCase.Category,
            Model = model,
            Provider = config.Provider,
            TimestampUtc = DateTimeOffset.UtcNow,
            FixtureVersion = manifest.SchemaVersion,
            Suite = manifest.Suite,
            Repetition = 0,
            Mode = mode,
            RequestedMode = mode == RunMode.Cold ? "cold" : "warm",
            ObservedResidencyState = "not-applicable",
            ResidencyEvidence = "unsupported case; no model load/unload or inference performed",
            EffectiveConfig = new BenchmarkEffectiveConfig
            {
                Endpoint = config.Endpoint,
                Temperature = config.Temperature,
                ContextWindow = config.ContextWindow,
                MaxOutputTokens = testCase.MaxOutputTokens ?? config.MaxOutputTokens,
                KeepAlive = config.KeepAlive,
                Concurrency = 1
            },
            TransportSuccess = false,
            GenerationCompleted = false,
            CompletionStatus = "Unsupported",
            FinishReason = "unsupported",
            Validations =
            [
                new CaseValidationResult { CheckName = "unsupported", Status = ValidationStatus.NotApplicable, Details = testCase.UnsupportedReason ?? "Unsupported in S2." }
            ],
            AutomatedValidationPassed = null,
            TaskValidationPassed = null,
            TaskDisposition = TaskDisposition.Unsupported,
            ManualReviewRequired = false,
            Unsupported = true,
            InfrastructureFailure = false,
            IsWarmup = false,
            Error = testCase.UnsupportedReason ?? "Unsupported in S2."
        };
    }

    private static IReadOnlyList<ChatMessage> BuildMessages(BenchmarkCase testCase)
    {
        var messages = new List<ChatMessage>();
        if (testCase.SystemMessages is { Count: > 0 })
        {
            foreach (var s in testCase.SystemMessages)
            {
                if (!string.IsNullOrWhiteSpace(s))
                {
                    messages.Add(ChatMessage.System(s));
                }
            }
        }

        messages.Add(ChatMessage.User(testCase.Prompt));
        return messages;
    }

    public static TimeSpan? ParseKeepAlive(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        value = value.Trim();
        if (string.Equals(value, "0", StringComparison.OrdinalIgnoreCase))
        {
            return TimeSpan.Zero;
        }
        if (value.EndsWith("ms", StringComparison.OrdinalIgnoreCase) && double.TryParse(value[..^2], out var ms))
        {
            return TimeSpan.FromMilliseconds(ms);
        }
        if (value.EndsWith("s", StringComparison.OrdinalIgnoreCase) && double.TryParse(value[..^1], out var s))
        {
            return TimeSpan.FromSeconds(s);
        }
        if (value.EndsWith("m", StringComparison.OrdinalIgnoreCase) && double.TryParse(value[..^1], out var m))
        {
            return TimeSpan.FromMinutes(m);
        }
        if (value.EndsWith("h", StringComparison.OrdinalIgnoreCase) && double.TryParse(value[..^1], out var h))
        {
            return TimeSpan.FromHours(h);
        }
        if (double.TryParse(value, out var seconds))
        {
            return TimeSpan.FromSeconds(seconds);
        }

        throw new ArgumentException($"Invalid keep_alive value '{value}'. Use values like 0, 30s, 15m, 1h.");
    }

    private static double? ComputeTokensPerSecond(ChatResponse? response)
    {
        var tokens = response?.Usage?.CompletionTokenCount;
        var evalMs = response?.Timing?.EvalDuration?.TotalMilliseconds;
        if (!tokens.HasValue || !evalMs.HasValue || evalMs.Value <= 0)
        {
            return null;
        }

        return tokens.Value / (evalMs.Value / 1000.0);
    }

    private static string AppendEvidence(string? existing, string addition)
        => string.IsNullOrWhiteSpace(existing) ? addition : $"{existing}; {addition}";
}

public sealed record ColdStateResult(string State, string? Note = null);
public sealed record ResidencyState(string RequestedMode, string ObservedState, string? Evidence = null);
