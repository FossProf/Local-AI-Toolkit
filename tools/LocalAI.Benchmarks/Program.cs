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
            return 2;
        }

        if (parsed.ShowHelp)
        {
            Console.WriteLine(BenchmarkCli.HelpText);
            return 0;
        }
        if (parsed.Error is not null)
        {
            Console.Error.WriteLine($"error: {parsed.Error}");
            Console.Error.WriteLine("Use --help for usage.");
            return 2;
        }

        var config = parsed.Config!;
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); Console.Error.WriteLine("Cancellation requested..."); };

        try
        {
            return await RunAsync(config, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Benchmark cancelled.");
            return 130;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    internal static async Task<int> RunAsync(BenchmarkRunConfig config, CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.UtcNow;
        var runId = Guid.NewGuid().ToString("N");
        var loader = new FixtureLoader();
        var fixture = loader.Load(ResolvePath(config.SuitePath));

        var provider = CreateProvider(config);
        var diagnostics = config.Provider == "ollama" ? new OllamaDiagnostics(new Uri(config.Endpoint)) : null;
        var evaluator = new ResponseEvaluator();
        var executor = new BenchmarkExecutor(provider, evaluator);
        var aggregator = new RunAggregator();
        var writer = new BenchmarkReportWriter();

        Console.WriteLine($"LocalAI.Benchmarks run={runId}");
        Console.WriteLine($"provider={config.Provider} endpoint={config.Endpoint} models={string.Join(",", config.Models)} suite={fixture.Suite} ({fixture.SchemaVersion})");
        Console.WriteLine($"mode warm={config.Warm} cold={config.Cold} warmups={config.WarmupRuns} repetitions={config.Repetitions} timeout={config.TimeoutSeconds}s");
        if (config.Cold)
            Console.WriteLine("warning: cold mode may unload the selected model and affect other local consumers.");

        var environment = diagnostics is not null
            ? await diagnostics.CaptureAsync(config.Models, cancellationToken).ConfigureAwait(false)
            : new EnvironmentSnapshot { CapturedAtUtc = DateTimeOffset.UtcNow, Os = System.Runtime.InteropServices.RuntimeInformation.OSDescription, DotnetRuntime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, ProviderName = config.Provider, ProviderEndpoint = config.Endpoint, Notes = "No provider diagnostics available." };

        Func<string, CancellationToken, Task<ColdStateResult>>? coldPreparer = null;
        if (config.Cold && diagnostics is not null)
        {
            coldPreparer = (model, ct) => diagnostics.TryPrepareColdAsync(model, config.VerifyCold, ct);
        }
        else if (config.Cold)
        {
            coldPreparer = (_, _) => Task.FromResult(new ColdStateResult("unverified", "no provider diagnostics"));
        }

        var runs = (await executor.ExecuteAsync(fixture, config, coldPreparer, msg => Console.WriteLine(msg), cancellationToken).ConfigureAwait(false))
            .Select(r => r with { RunId = runId }).ToList();

        var report = new BenchmarkReport
        {
            SchemaVersion = "1.0",
            RunId = runId,
            StartedAtUtc = started,
            CompletedAtUtc = DateTimeOffset.UtcNow,
            Config = config,
            Environment = environment,
            Runs = runs,
            Summaries = aggregator.Summarize(runs),
            Totals = aggregator.Totals(runs)
        };

        var outputDir = ResolvePath(config.OutputDirectory);
        var paths = writer.Write(report, outputDir);

        PrintConsoleSummary(report, paths);
        return 0;
    }

    internal static IChatProvider CreateProvider(BenchmarkRunConfig config)
    {
        if (!string.Equals(config.Provider, "ollama", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unsupported provider '{config.Provider}'.");

        var options = new OllamaOptions
        {
            Endpoint = new Uri(config.Endpoint),
            DefaultModel = config.Models.FirstOrDefault() ?? OllamaOptions.Default.DefaultModel,
            MaxConcurrency = 1,
            Defaults = new OllamaOptions.ChatRequestDefaults
            {
                Temperature = config.Temperature,
                ContextWindow = config.ContextWindow,
                MaxOutputTokens = config.MaxOutputTokens,
                KeepAlive = BenchmarkExecutor.ParseKeepAlive(config.KeepAlive)
            }
        };
        return new OllamaChatProvider(options);
    }

    internal static string ResolvePath(string path)
    {
        if (Path.IsPathRooted(path)) return path;
        return Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, path));
    }

    private static void PrintConsoleSummary(BenchmarkReport report, BenchmarkReportPaths paths)
    {
        Console.WriteLine();
        Console.WriteLine("=== Benchmark Summary ===");
        Console.WriteLine($"runs={report.Totals.TotalRuns} transport_ok={report.Totals.TransportSuccesses} completed={report.Totals.GenerationCompleted} task_pass={report.Totals.TaskValidationPassed} task_fail={report.Totals.TaskValidationFailed} manual_review={report.Totals.ManualReviewRequired} unsupported={report.Totals.Unsupported} cancelled={report.Totals.Cancelled} timed_out={report.Totals.TimedOut}");
        foreach (var s in report.Summaries)
        {
            Console.WriteLine($"case={s.CaseId} model={s.Model} mode={s.Mode} n={s.SampleCount} pass={s.TaskValidationPassCount} fail={s.TaskValidationFailCount} manual={s.ManualReviewCount} wall_med_ms={(s.WallClockMedianMs.HasValue ? s.WallClockMedianMs.Value.ToString("0.###") : "n/a")} tps_med={(s.TokensPerSecondMedian.HasValue ? s.TokensPerSecondMedian.Value.ToString("0.###") : "n/a")}");
        }
        Console.WriteLine($"json={paths.JsonPath}");
        Console.WriteLine($"csv={paths.CsvPath}");
        Console.WriteLine($"summary={paths.SummaryPath}");
    }
}
