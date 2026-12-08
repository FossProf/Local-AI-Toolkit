using System.Text;
using LocalAI.Benchmarks.Cli;
using LocalAI.Benchmarks.Diagnostics;
using LocalAI.Benchmarks.Evaluation;
using LocalAI.Benchmarks.Execution;
using LocalAI.Benchmarks.Model;
using LocalAI.Benchmarks.Reporting;
using LocalAI.Core.Abstractions;
using LocalAI.Providers.Ollama;

namespace LocalAI.Benchmarks;

public static class Program
{
    public const int ExitSuccess = 0;
    public const int ExitInfrastructureFailure = 1;
    public const int ExitInvalidConfiguration = 2;
    public const int ExitCancelled = 130;

    public static async Task<int> Main(string[] args)
    {
        CliParseResult parsed;
        try
        {
            parsed = BenchmarkCli.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            Console.Error.WriteLine();
            Console.Error.WriteLine(BenchmarkCli.HelpText);
            return ExitInvalidConfiguration;
        }

        if (parsed.ShowHelp)
        {
            Console.WriteLine(BenchmarkCli.HelpText);
            return ExitSuccess;
        }

        if (parsed.Error is not null)
        {
            Console.Error.WriteLine($"error: {parsed.Error}");
            Console.Error.WriteLine("Use --help for usage.");
            return ExitInvalidConfiguration;
        }

        var config = parsed.Config!;
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
            Console.Error.WriteLine("Cancellation requested...");
        };

        try
        {
            return await RunAsync(config, cts.Token).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return ExitInvalidConfiguration;
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return ExitInvalidConfiguration;
        }
    }

    public static async Task<int> RunAsync(BenchmarkRunConfig config, CancellationToken cancellationToken, Func<LocalAI.Core.Abstractions.IChatProvider>? providerFactory = null)
    {
        var started = DateTimeOffset.UtcNow;
        var runId = Guid.NewGuid().ToString("N");
        var loader = new FixtureLoader();
        BenchmarkFixtureManifest fixture;
        try
        {
            fixture = loader.Load(ResolvePath(config.SuitePath));
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or ArgumentException)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return ExitInvalidConfiguration;
        }

        var ownedProvider = providerFactory?.Invoke() ?? CreateProvider(config);
        using var providerScope = ownedProvider as IDisposable;
        var provider = ownedProvider;
        using var diagnostics = config.Provider == "ollama" ? new OllamaDiagnostics(new Uri(config.Endpoint)) : null;
        var evaluator = new ResponseEvaluator();
        var executor = new BenchmarkExecutor(provider, evaluator);
        var aggregator = new RunAggregator();
        var writer = new BenchmarkReportWriter();

        Console.WriteLine($"LocalAI.Benchmarks run={runId}");
        Console.WriteLine($"provider={config.Provider} endpoint={config.Endpoint} models={string.Join(",", config.Models)} suite={fixture.Suite} ({fixture.SchemaVersion})");
        Console.WriteLine($"mode warm={config.Warm} cold={config.Cold} warmups={config.WarmupRuns} repetitions={config.Repetitions} timeout={config.TimeoutSeconds}s");
        if (config.Cold)
        {
            Console.WriteLine("warning: cold mode may unload the selected model and affect other local consumers.");
        }

        EnvironmentSnapshot environment;
        try
        {
            environment = diagnostics is not null
                ? await diagnostics.CaptureAsync(config.Models, cancellationToken).ConfigureAwait(false)
                : new EnvironmentSnapshot
                {
                    CapturedAtUtc = DateTimeOffset.UtcNow,
                    Os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                    DotnetRuntime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                    ProviderName = config.Provider,
                    ProviderEndpoint = config.Endpoint,
                    Notes = "No provider diagnostics available."
                };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            environment = new EnvironmentSnapshot
            {
                CapturedAtUtc = DateTimeOffset.UtcNow,
                Os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                DotnetRuntime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                ProviderName = config.Provider,
                ProviderEndpoint = config.Endpoint,
                Notes = $"Environment capture failed: {ex.Message}"
            };
        }

        Func<string, CancellationToken, Task<ResidencyState>>? residencyProbe = null;
        Func<string, CancellationToken, Task<ColdStateResult>>? coldPreparer = null;
        if (diagnostics is not null)
        {
            residencyProbe = (model, ct) => diagnostics.ObserveResidencyAsync(model, ct);
            if (config.Cold)
            {
                coldPreparer = (model, ct) => diagnostics.TryPrepareColdAsync(model, config.VerifyCold, ct);
            }
        }
        else if (config.Cold)
        {
            coldPreparer = (_, _) => Task.FromResult(new ColdStateResult("unverified", "no provider diagnostics"));
        }

        List<BenchmarkRunResult> runs = new();
        string? executionError = null;
        var executionInfrastructureFailure = false;
        var cancelled = false;

        try
        {
            var executed = await executor.ExecuteAsync(fixture, config, residencyProbe, coldPreparer, msg => Console.WriteLine(msg), cancellationToken).ConfigureAwait(false);
            runs = executed.Select(r => r with { RunId = runId }).ToList();
        }
        catch (BenchmarkExecutionException ex)
        {
            runs = ex.PartialRuns.Select(r => r with { RunId = runId }).ToList();
            cancelled = ex.Cancelled || cancellationToken.IsCancellationRequested;
            executionInfrastructureFailure = !cancelled;
            executionError = cancelled ? "Benchmark cancelled by user." : ex.Message;
            if (!cancelled)
            {
                Console.Error.WriteLine($"error: {ex.Message}");
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            executionError = "Benchmark cancelled by user.";
        }
        catch (Exception ex)
        {
            executionInfrastructureFailure = true;
            executionError = ex.Message;
            Console.Error.WriteLine($"error: {ex.Message}");
        }

        var report = new BenchmarkReport
        {
            SchemaVersion = "1.1",
            RunId = runId,
            StartedAtUtc = started,
            CompletedAtUtc = DateTimeOffset.UtcNow,
            Config = config,
            Environment = environment,
            Runs = runs,
            Summaries = aggregator.Summarize(runs),
            CategorySummaries = aggregator.SummarizeCategories(runs),
            Totals = aggregator.Totals(runs),
            ExecutionError = executionError
        };

        BenchmarkReportPaths? paths = null;
        try
        {
            var outputDir = ResolvePath(config.OutputDirectory);
            paths = writer.Write(report, outputDir);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: failed to write report: {ex.Message}");
            return ExitInfrastructureFailure;
        }

        PrintConsoleSummary(report, paths);

        if (cancelled)
        {
            Console.Error.WriteLine("Benchmark cancelled.");
            return ExitCancelled;
        }

        if (executionInfrastructureFailure)
        {
            return ExitInfrastructureFailure;
        }

        if (report.Totals.InfrastructureFailures > 0 || report.Totals.TimedOut > 0)
        {
            Console.Error.WriteLine("Benchmark completed with infrastructure failures/timeouts. See report for details.");
            return ExitInfrastructureFailure;
        }

        return ExitSuccess;
    }

    internal static IDisposableChatProvider CreateProvider(BenchmarkRunConfig config)
    {
        if (!string.Equals(config.Provider, "ollama", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Unsupported provider '{config.Provider}'.");
        }

        var options = new OllamaOptions
        {
            Endpoint = new Uri(config.Endpoint),
            DefaultModel = config.Models.FirstOrDefault() ?? OllamaOptions.Default.DefaultModel,
            MaxConcurrency = 1,
            InferenceTimeout = TimeSpan.FromSeconds(config.TimeoutSeconds),
            HealthTimeout = OllamaOptions.DefaultHealthTimeout,
            Defaults = new OllamaOptions.ChatRequestDefaults
            {
                Temperature = config.Temperature,
                ContextWindow = config.ContextWindow,
                MaxOutputTokens = config.MaxOutputTokens,
                KeepAlive = BenchmarkExecutor.ParseKeepAlive(config.KeepAlive)
            }
        };

        return new OllamaChatProviderAdapter(new OllamaChatProvider(options));
    }

    internal static string ResolvePath(string path)
    {
        if (Path.IsPathRooted(path))
        {
            return path;
        }

        return Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, path));
    }

    private static void PrintConsoleSummary(BenchmarkReport report, BenchmarkReportPaths paths)
    {
        Console.WriteLine();
        Console.WriteLine("=== Benchmark Summary ===");
        Console.WriteLine($"runs={report.Totals.TotalRuns} measured={report.Totals.MeasuredRuns} warmups={report.Totals.WarmupRuns} transport_ok={report.Totals.TransportSuccesses} completed={report.Totals.GenerationCompleted} task_pass={report.Totals.TaskPassed} task_fail={report.Totals.TaskFailed} manual_review={report.Totals.ManualReviewRequired} unsupported={report.Totals.Unsupported} unevaluated={report.Totals.Unevaluated} infra_fail={report.Totals.InfrastructureFailures} cancelled={report.Totals.Cancelled} timed_out={report.Totals.TimedOut}");
        Console.WriteLine($"eligible_task_denominator={report.Totals.EligibleTaskDenominator} eligible_automated_denominator={report.Totals.EligibleAutomatedDenominator}");
        foreach (var s in report.CategorySummaries)
        {
            var taskRate = s.TaskPassRate.HasValue ? s.TaskPassRate.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "n/a";
            Console.WriteLine($"category={s.Category} model={s.Model} mode={s.Mode} measured={s.MeasuredCount} pass={s.TaskPassedCount} fail={s.TaskFailedCount} manual={s.ManualReviewRequiredCount} unsupported={s.UnsupportedCount} unevaluated={s.UnevaluatedCount} infra={s.InfrastructureFailureCount} task_rate={taskRate} denom={s.EligibleTaskDenominator}");
        }
        Console.WriteLine($"json={paths.JsonPath}");
        Console.WriteLine($"csv={paths.CsvPath}");
        Console.WriteLine($"summary={paths.SummaryPath}");
    }
}

internal interface IDisposableChatProvider : IChatProvider, IDisposable
{
}

internal sealed class OllamaChatProviderAdapter : IDisposableChatProvider
{
    private readonly OllamaChatProvider _inner;

    public OllamaChatProviderAdapter(OllamaChatProvider inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public string ProviderId => _inner.ProviderId;
    public Task<LocalAI.Core.Models.ChatResponse> SendChatAsync(LocalAI.Core.Models.ChatRequest request, CancellationToken cancellationToken = default) => _inner.SendChatAsync(request, cancellationToken);
    public Task<IReadOnlyList<LocalAI.Core.Models.ModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) => _inner.ListModelsAsync(cancellationToken);
    public Task<bool> IsModelAvailableAsync(string modelName, CancellationToken cancellationToken = default) => _inner.IsModelAvailableAsync(modelName, cancellationToken);
    public Task<LocalAI.Core.Models.ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken = default) => _inner.CheckHealthAsync(cancellationToken);
    public void Dispose() => _inner.Dispose();
}
