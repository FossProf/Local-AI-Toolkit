using System.Text.Json;
using LocalAI.Benchmarks.Cli;
using LocalAI.Benchmarks.Evaluation;
using LocalAI.Benchmarks.Execution;
using LocalAI.Benchmarks.Model;
using LocalAI.Benchmarks.Reporting;
using LocalAI.Core.Models;

namespace LocalAI.Benchmarks.Tests;

public class BenchmarkCoreTests
{
    [Fact]
    public void Cli_Parse_Defaults_And_Overrides()
    {
        var result = BenchmarkCli.Parse(["--model", "qwen2.5:7b,gemma3:1b", "--repetitions", "3", "--mode", "both", "--verify-cold", "--case", "a,b"]);
        Assert.False(result.ShowHelp);
        Assert.Null(result.Error);
        var cfg = Assert.IsType<BenchmarkRunConfig>(result.Config);
        Assert.Equal(["qwen2.5:7b", "gemma3:1b"], cfg.Models);
        Assert.Equal(3, cfg.Repetitions);
        Assert.True(cfg.Warm);
        Assert.True(cfg.Cold);
        Assert.True(cfg.VerifyCold);
        Assert.Equal(["a", "b"], cfg.CaseIds);
    }

    [Fact]
    public void Cli_Parse_Rejects_Invalid_Args()
    {
        var bad = BenchmarkCli.Parse(["--repetitions", "0"]);
        Assert.NotNull(bad.Error);
        var unknown = BenchmarkCli.Parse(["--nope"]);
        Assert.Contains("Unknown argument", unknown.Error);
    }

    [Fact]
    public void FixtureLoader_Loads_And_Rejects_Duplicates()
    {
        var loader = new FixtureLoader();
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../tools/LocalAI.Benchmarks/Fixtures/core-quality-v1.json"));
        var manifest = loader.Load(path);
        Assert.Equal("core-quality-v1", manifest.Suite);
        Assert.Contains(manifest.Cases, c => c.Id == "inspection-summary");

        var bad = Path.GetTempFileName();
        File.WriteAllText(bad, "{\"schemaVersion\":\"1\",\"suite\":\"x\",\"cases\":[{\"id\":\"a\",\"category\":\"c\",\"description\":\"d\",\"prompt\":\"p\"},{\"id\":\"a\",\"category\":\"c\",\"description\":\"d\",\"prompt\":\"p\"}]}");
        try { Assert.Throws<InvalidDataException>(() => loader.Load(bad)); }
        finally { File.Delete(bad); }
    }

    [Fact]
    public void Evaluator_Distinguishes_Exact_And_Normalized_And_Json()
    {
        var evaluator = new ResponseEvaluator();
        var exactCase = new BenchmarkCase { Id = "e", Category = "instruction", Description = "d", Prompt = "p", Expectations = new BenchmarkExpectations { ExactMatch = "Hello", NormalizedExactMatch = "hello" } };
        var response = new ChatResponse { Content = "hello", Model = "m", Status = ChatCompletionStatus.Completed, FinishReason = "stop" };
        var results = evaluator.Evaluate(exactCase, response, true, null);
        Assert.Contains(results, r => r.CheckName == "exact_match" && r.Status == ValidationStatus.Fail);
        Assert.Contains(results, r => r.CheckName == "normalized_exact_match" && r.Status == ValidationStatus.Pass);

        var jsonCase = new BenchmarkCase { Id = "j", Category = "json", Description = "d", Prompt = "p", Expectations = new BenchmarkExpectations { Json = new JsonExpectation { MustBeValidJson = true, RequiredProperties = ["status"], ExpectedStringValues = new Dictionary<string, string> { ["status"] = "ok" } } } };
        var jsonResp = new ChatResponse { Content = "{\"status\":\"ok\"}", Model = "m", Status = ChatCompletionStatus.Completed };
        var jsonResults = evaluator.Evaluate(jsonCase, jsonResp, true, null);
        Assert.DoesNotContain(jsonResults, r => r.Status == ValidationStatus.Fail);
    }

    [Fact]
    public void Evaluator_Marks_Manual_Review_And_Task_Success_Separately()
    {
        var evaluator = new ResponseEvaluator();
        var testCase = new BenchmarkCase { Id = "m", Category = "inspection", Description = "d", Prompt = "p", RequiresManualReview = true, Expectations = new BenchmarkExpectations { RequiredContains = ["Reason"] } };
        var response = new ChatResponse { Content = "Reason: x", Model = "m", Status = ChatCompletionStatus.Completed };
        var results = evaluator.Evaluate(testCase, response, true, null);
        Assert.Contains(results, r => r.CheckName == "manual_review" && r.Status == ValidationStatus.ManualReviewRequired);
        Assert.True(ResponseEvaluator.IsTaskPassed(results));
    }

    [Fact]
    public async Task Executor_Records_Repetitions_Timeout_Cancellation_And_Missing_Metrics()
    {
        var manifest = new BenchmarkFixtureManifest { SchemaVersion = "1", Suite = "s", Cases = [new BenchmarkCase { Id = "c1", Category = "cat", Description = "d", Prompt = "p", Expectations = new BenchmarkExpectations { ExactMatch = "ok" } }] };
        var cfg = new BenchmarkRunConfig { Models = ["m1"], Endpoint = "http://127.0.0.1:11434", Provider = "ollama", SuitePath = "s.json", Repetitions = 2, WarmupRuns = 0, TimeoutSeconds = 120, Temperature = 0.1, ContextWindow = 4096, KeepAlive = "15m", OutputDirectory = "out", Warm = true, Cold = false };

        int call = 0;
        var provider = new FakeChatProvider((req, ct) =>
        {
            call++;
            return Task.FromResult(new ChatResponse { Content = "ok", Model = req.Model, Status = ChatCompletionStatus.Completed, FinishReason = "stop", Usage = null, Timing = null });
        });
        var executor = new BenchmarkExecutor(provider);
        var runs = await executor.ExecuteAsync(manifest, cfg, null, null, CancellationToken.None);
        Assert.Equal(2, runs.Count);
        Assert.All(runs, r => { Assert.Null(r.TokensPerSecond); Assert.Null(r.ProviderTotalMs); Assert.True(r.TaskValidationPassed); });

        // timeout
        var slow = new FakeChatProvider(async (req, ct) => { await Task.Delay(3000, ct); return new ChatResponse { Content = "ok", Model = req.Model, Status = ChatCompletionStatus.Completed }; });
        var timeoutRuns = await new BenchmarkExecutor(slow).ExecuteAsync(manifest, new BenchmarkRunConfig { Models = ["m1"], Endpoint = cfg.Endpoint, Provider = cfg.Provider, SuitePath = cfg.SuitePath, Repetitions = 1, WarmupRuns = 0, TimeoutSeconds = 1, Temperature = 0.1, ContextWindow = 4096, KeepAlive = "15m", OutputDirectory = "out", Warm = true, Cold = false }, null, null, CancellationToken.None);
        Assert.True(timeoutRuns[0].TimedOut);
        Assert.True(timeoutRuns[0].Cancelled);
        Assert.False(timeoutRuns[0].TransportSuccess);

        // cancellation
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelling = new FakeChatProvider((req, ct) => { ct.ThrowIfCancellationRequested(); return Task.FromResult(new ChatResponse { Content = "ok", Model = req.Model, Status = ChatCompletionStatus.Completed }); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new BenchmarkExecutor(cancelling).ExecuteAsync(manifest, cfg with { Repetitions = 1 }, null, null, cts.Token));
    }

    [Fact]
    public void Aggregator_And_ReportWriter_Produce_Summary_And_Csv()
    {
        var runs = new List<BenchmarkRunResult>
        {
            new() { RunId="r", CaseId="c1", Category="instruction", Model="m", Provider="ollama", TimestampUtc=DateTimeOffset.UtcNow, FixtureVersion="1", Suite="s", Repetition=1, Mode=RunMode.Warm, ColdState="not-requested", EffectiveConfig=new BenchmarkEffectiveConfig{ Endpoint="http://127.0.0.1:11434", Temperature=0.1, ContextWindow=4096, KeepAlive="15m", Concurrency=1 }, TransportSuccess=true, GenerationCompleted=true, CompletionStatus="Completed", WallClockMs=100, TokensPerSecond=10, TaskValidationPassed=true, Validations=[] },
            new() { RunId="r", CaseId="c1", Category="instruction", Model="m", Provider="ollama", TimestampUtc=DateTimeOffset.UtcNow, FixtureVersion="1", Suite="s", Repetition=2, Mode=RunMode.Warm, ColdState="not-requested", EffectiveConfig=new BenchmarkEffectiveConfig{ Endpoint="http://127.0.0.1:11434", Temperature=0.1, ContextWindow=4096, KeepAlive="15m", Concurrency=1 }, TransportSuccess=true, GenerationCompleted=true, CompletionStatus="Completed", WallClockMs=200, TokensPerSecond=20, TaskValidationPassed=false, Validations=[] }
        };
        var agg = new RunAggregator();
        var summary = Assert.Single(agg.Summarize(runs));
        Assert.Equal(150, summary.WallClockMedianMs);
        Assert.Equal(15, summary.TokensPerSecondMedian);
        Assert.Equal(1, summary.TaskValidationPassCount);
        Assert.Equal(1, summary.TaskValidationFailCount);

        var report = new BenchmarkReport
        {
            SchemaVersion = "1.0",
            RunId = "r",
            StartedAtUtc = DateTimeOffset.UtcNow,
            CompletedAtUtc = DateTimeOffset.UtcNow,
            Config = new BenchmarkRunConfig { Models = ["m"], Endpoint = "http://127.0.0.1:11434", Provider = "ollama", SuitePath = "s.json", Repetitions = 2, WarmupRuns = 0, TimeoutSeconds = 30, Temperature = 0.1, ContextWindow = 4096, KeepAlive = "15m", OutputDirectory = "out" },
            Environment = new EnvironmentSnapshot { CapturedAtUtc = DateTimeOffset.UtcNow, ProviderName = "ollama", ProviderEndpoint = "http://127.0.0.1:11434" },
            Runs = runs,
            Summaries = [summary],
            Totals = agg.Totals(runs)
        };
        var csv = BenchmarkReportWriter.BuildCsv(report);
        Assert.Contains("run_id,timestamp_utc", csv);
        Assert.Contains("c1", csv);
        var md = BenchmarkReportWriter.BuildMarkdownSummary(report);
        Assert.Contains("Per-case Summary", md);
        Assert.Contains("manual review", md.ToLowerInvariant());
    }
}
