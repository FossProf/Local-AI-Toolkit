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
        var badKeepAlive = BenchmarkCli.Parse(["--mode", "warm", "--keep-alive", "0"]);
        Assert.Contains("Incompatible", badKeepAlive.Error);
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
    public async Task Executor_Records_Repetitions_Timeout_And_Missing_Metrics()
    {
        var manifest = new BenchmarkFixtureManifest { SchemaVersion = "1", Suite = "s", Cases = [new BenchmarkCase { Id = "c1", Category = "cat", Description = "d", Prompt = "p", Expectations = new BenchmarkExpectations { ExactMatch = "ok" } }] };
        var cfg = new BenchmarkRunConfig { Models = ["m1"], Endpoint = "http://127.0.0.1:11434", Provider = "ollama", SuitePath = "s.json", Repetitions = 2, WarmupRuns = 0, TimeoutSeconds = 120, Temperature = 0.1, ContextWindow = 4096, KeepAlive = "15m", OutputDirectory = "out", Warm = true, Cold = false };

        var provider = new FakeChatProvider((req, ct) => Task.FromResult(new ChatResponse { Content = "ok", Model = req.Model, Status = ChatCompletionStatus.Completed, FinishReason = "stop", Usage = null, Timing = null }));
        var executor = new BenchmarkExecutor(provider);
        var runs = await executor.ExecuteAsync(manifest, cfg, null, null, null, CancellationToken.None);
        Assert.Equal(2, runs.Count);
        Assert.All(runs, r => { Assert.Null(r.TokensPerSecond); Assert.Null(r.ProviderTotalMs); Assert.Equal(TaskDisposition.Passed, r.TaskDisposition); Assert.False(r.IsWarmup); });

        var slow = new FakeChatProvider(async (req, ct) => { await Task.Delay(3000, ct); return new ChatResponse { Content = "ok", Model = req.Model, Status = ChatCompletionStatus.Completed }; });
        var timeoutRuns = await new BenchmarkExecutor(slow).ExecuteAsync(manifest, new BenchmarkRunConfig { Models = ["m1"], Endpoint = cfg.Endpoint, Provider = cfg.Provider, SuitePath = cfg.SuitePath, Repetitions = 1, WarmupRuns = 0, TimeoutSeconds = 1, Temperature = 0.1, ContextWindow = 4096, KeepAlive = "15m", OutputDirectory = "out", Warm = true, Cold = false }, null, null, null, CancellationToken.None);
        Assert.True(timeoutRuns[0].TimedOut);
        Assert.False(timeoutRuns[0].Cancelled);
        Assert.False(timeoutRuns[0].TransportSuccess);
        Assert.Equal(TaskDisposition.TimedOut, timeoutRuns[0].TaskDisposition);
        Assert.Null(timeoutRuns[0].AutomatedValidationPassed);
    }

    [Fact]
    public async Task Executor_ProviderTimeout_IsTimeoutNotCancellation()
    {
        var manifest = new BenchmarkFixtureManifest { SchemaVersion = "1", Suite = "s", Cases = [new BenchmarkCase { Id = "c1", Category = "cat", Description = "d", Prompt = "p", Expectations = new BenchmarkExpectations { ExactMatch = "ok" } }] };
        var cfg = new BenchmarkRunConfig { Models = ["m1"], Endpoint = "http://127.0.0.1:11434", Provider = "ollama", SuitePath = "s.json", Repetitions = 1, WarmupRuns = 0, TimeoutSeconds = 30, Temperature = 0.1, ContextWindow = 4096, KeepAlive = "15m", OutputDirectory = "out", Warm = true, Cold = false };

        var provider = new FakeChatProvider((req, ct) => throw new AiProviderException(AiProviderErrorCategory.Timeout, "provider deadline"));
        var runs = await new BenchmarkExecutor(provider).ExecuteAsync(manifest, cfg, null, null, null, CancellationToken.None);

        var run = Assert.Single(runs);
        Assert.True(run.TimedOut);
        Assert.False(run.Cancelled);
        Assert.False(run.TransportSuccess);
        Assert.False(run.InfrastructureFailure);
        Assert.Equal(TaskDisposition.TimedOut, run.TaskDisposition);
        Assert.Null(run.AutomatedValidationPassed);
        Assert.Contains(run.Validations, v => v.CheckName == "timeout");
    }

    [Fact]
    public async Task Program_ProviderTimeout_PersistsTimeoutAndReturnsInfrastructureExit()
    {
        var fixturePath = Path.GetTempFileName();
        var outDir = Path.Combine(Path.GetTempPath(), "localai-bench-timeout-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDir);
        File.WriteAllText(fixturePath, "{\"schemaVersion\":\"1\",\"suite\":\"s\",\"cases\":[{\"id\":\"c1\",\"category\":\"cat\",\"description\":\"d\",\"prompt\":\"p1\",\"expectations\":{\"exactMatch\":\"ok\"}}]}");
        try
        {
            var cfg = new BenchmarkRunConfig { Models = ["m1"], Endpoint = "http://127.0.0.1:11434", Provider = "fake", SuitePath = fixturePath, Repetitions = 2, WarmupRuns = 0, TimeoutSeconds = 30, Temperature = 0.1, ContextWindow = 4096, KeepAlive = "15m", OutputDirectory = outDir, Warm = true, Cold = false };
            var calls = 0;
            var provider = new FakeChatProvider((req, ct) =>
            {
                calls++;
                if (calls == 1) throw new AiProviderException(AiProviderErrorCategory.Timeout, "provider deadline");
                return Task.FromResult(new ChatResponse { Content = "ok", Model = req.Model, Status = ChatCompletionStatus.Completed, FinishReason = "stop" });
            });

            var code = await Program.RunAsync(cfg, CancellationToken.None, () => provider);

            Assert.Equal(Program.ExitInfrastructureFailure, code);
            Assert.NotEqual(Program.ExitCancelled, code);
            Assert.Equal(2, calls);

            var json = Directory.GetFiles(outDir, "*.json").Single();
            var report = JsonSerializer.Deserialize<BenchmarkReport>(File.ReadAllText(json), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Assert.NotNull(report);
            Assert.Equal(2, report!.Runs.Count);
            Assert.Equal(1, report.Totals.TimedOut);
            Assert.Equal(0, report.Totals.Cancelled);

            var timedOut = report.Runs[0];
            Assert.True(timedOut.TimedOut);
            Assert.False(timedOut.Cancelled);
            Assert.Equal(TaskDisposition.TimedOut, timedOut.TaskDisposition);

            var subsequent = report.Runs[1];
            Assert.False(subsequent.TimedOut);
            Assert.False(subsequent.Cancelled);
            Assert.Equal(TaskDisposition.Passed, subsequent.TaskDisposition);
        }
        finally
        {
            File.Delete(fixturePath);
            if (Directory.Exists(outDir)) Directory.Delete(outDir, recursive: true);
        }
    }

    [Fact]
    public async Task Executor_Observes_Residency_Before_Each_Measured_Run_And_Cold_Prepares_Per_Repetition()
    {
        var manifest = new BenchmarkFixtureManifest { SchemaVersion = "1", Suite = "s", Cases = [new BenchmarkCase { Id = "c1", Category = "cat", Description = "d", Prompt = "p", Expectations = new BenchmarkExpectations { ExactMatch = "ok" } }] };
        var cfg = new BenchmarkRunConfig { Models = ["m1"], Endpoint = "http://127.0.0.1:11434", Provider = "ollama", SuitePath = "s.json", Repetitions = 2, WarmupRuns = 0, TimeoutSeconds = 30, Temperature = 0.1, ContextWindow = 4096, KeepAlive = "15m", OutputDirectory = "out", Warm = true, Cold = true, VerifyCold = true };

        var provider = new FakeChatProvider((req, ct) => Task.FromResult(new ChatResponse { Content = "ok", Model = req.Model, Status = ChatCompletionStatus.Completed, FinishReason = "stop" }));
        var residencyCalls = 0;
        var coldCalls = 0;
        var runs = await new BenchmarkExecutor(provider).ExecuteAsync(manifest, cfg,
            (model, ct) =>
            {
                residencyCalls++;
                var state = residencyCalls == 1 ? "loaded" : "not-loaded";
                return Task.FromResult(new ResidencyState("warm", state, state == "loaded" ? "model present in /api/ps" : "model absent from /api/ps"));
            },
            (model, ct) =>
            {
                coldCalls++;
                return Task.FromResult(new ColdStateResult(coldCalls == 1 ? "verified-cold" : "unverified-cold", coldCalls == 1 ? "absent after unload" : "still loaded after unload"));
            },
            null, CancellationToken.None);

        Assert.Equal(4, runs.Count);
        Assert.Equal(["loaded", "not-loaded"], runs.Where(r => r.Mode == RunMode.Warm).Select(r => r.ObservedResidencyState).ToArray());
        Assert.Equal(["verified-cold", "unverified-cold"], runs.Where(r => r.Mode == RunMode.Cold).Select(r => r.ObservedResidencyState).ToArray());
        Assert.All(runs, r => Assert.False(string.IsNullOrWhiteSpace(r.ResidencyEvidence)));
        Assert.Equal(2, residencyCalls); // only warm measured runs
        Assert.Equal(2, coldCalls); // once per cold measured run
    }

    [Fact]
    public async Task Executor_Cold_Warmup_Does_Not_Establish_Warm_Residency_For_Measured_Run()
    {
        var manifest = new BenchmarkFixtureManifest { SchemaVersion = "1", Suite = "s", Cases = [new BenchmarkCase { Id = "c1", Category = "cat", Description = "d", Prompt = "p", Expectations = new BenchmarkExpectations { ExactMatch = "ok" } }] };
        var cfg = new BenchmarkRunConfig { Models = ["m1"], Endpoint = "http://127.0.0.1:11434", Provider = "ollama", SuitePath = "s.json", Repetitions = 1, WarmupRuns = 1, TimeoutSeconds = 30, Temperature = 0.1, ContextWindow = 4096, KeepAlive = "15m", OutputDirectory = "out", Warm = true, Cold = false };
        var provider = new FakeChatProvider((req, ct) => Task.FromResult(new ChatResponse { Content = "ok", Model = req.Model, Status = ChatCompletionStatus.Completed, FinishReason = "stop" }));
        var probeStates = new Queue<string>(["not-loaded", "loaded"]);
        var runs = await new BenchmarkExecutor(provider).ExecuteAsync(manifest, cfg,
            (model, ct) => Task.FromResult(new ResidencyState("warm", probeStates.Dequeue(), "observed before request")),
            null, null, CancellationToken.None);

        Assert.Equal(2, runs.Count);
        Assert.True(runs[0].IsWarmup);
        Assert.Equal("not-loaded", runs[0].ObservedResidencyState);
        Assert.False(runs[1].IsWarmup);
        Assert.Equal("loaded", runs[1].ObservedResidencyState);
    }

    [Fact]
    public async Task Executor_Cancellation_Throws_And_Infrastructure_Failure_Continues()
    {
        var manifest = new BenchmarkFixtureManifest { SchemaVersion = "1", Suite = "s", Cases = [new BenchmarkCase { Id = "c1", Category = "cat", Description = "d", Prompt = "p", Expectations = new BenchmarkExpectations { ExactMatch = "ok" } }, new BenchmarkCase { Id = "c2", Category = "cat", Description = "d2", Prompt = "p2", Expectations = new BenchmarkExpectations { ExactMatch = "ok" } }] };
        var cfg = new BenchmarkRunConfig { Models = ["m1"], Endpoint = "http://127.0.0.1:11434", Provider = "ollama", SuitePath = "s.json", Repetitions = 1, WarmupRuns = 0, TimeoutSeconds = 30, Temperature = 0.1, ContextWindow = 4096, KeepAlive = "15m", OutputDirectory = "out", Warm = true, Cold = false };

        var calls = 0;
        var flaky = new FakeChatProvider((req, ct) =>
        {
            calls++;
            if (req.Messages.Last().Content == "p") throw new HttpRequestException("connection refused");
            return Task.FromResult(new ChatResponse { Content = "ok", Model = req.Model, Status = ChatCompletionStatus.Completed, FinishReason = "stop" });
        });
        var runs = await new BenchmarkExecutor(flaky).ExecuteAsync(manifest, cfg, null, null, null, CancellationToken.None);
        Assert.Equal(2, runs.Count);
        Assert.Equal(TaskDisposition.InfrastructureFailure, runs[0].TaskDisposition);
        Assert.Null(runs[0].AutomatedValidationPassed);
        Assert.False(runs[0].TransportSuccess);
        Assert.Equal(TaskDisposition.Passed, runs[1].TaskDisposition);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelling = new FakeChatProvider((req, ct) => { ct.ThrowIfCancellationRequested(); return Task.FromResult(new ChatResponse { Content = "ok", Model = req.Model, Status = ChatCompletionStatus.Completed }); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new BenchmarkExecutor(cancelling).ExecuteAsync(manifest, cfg, null, null, null, cts.Token));
    }

    [Fact]
    public async Task Program_Persists_Partial_Report_On_Cancellation_After_Successful_Run()
    {
        var fixturePath = Path.GetTempFileName();
        var outDir = Path.Combine(Path.GetTempPath(), "localai-bench-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDir);
        File.WriteAllText(fixturePath, "{\"schemaVersion\":\"1\",\"suite\":\"s\",\"cases\":[{\"id\":\"c1\",\"category\":\"cat\",\"description\":\"d\",\"prompt\":\"p1\",\"expectations\":{\"exactMatch\":\"ok\"}},{\"id\":\"c2\",\"category\":\"cat\",\"description\":\"d2\",\"prompt\":\"p2\",\"expectations\":{\"exactMatch\":\"ok\"}}]}");
        try
        {
            var cfg = new BenchmarkRunConfig { Models = ["m1"], Endpoint = "http://127.0.0.1:11434", Provider = "fake", SuitePath = fixturePath, Repetitions = 1, WarmupRuns = 0, TimeoutSeconds = 30, Temperature = 0.1, ContextWindow = 4096, KeepAlive = "15m", OutputDirectory = outDir, Warm = true, Cold = false };
            var calls = 0;
            using var cts = new CancellationTokenSource();
            var provider = new FakeChatProvider((req, ct) =>
            {
                calls++;
                if (calls >= 2) { cts.Cancel(); ct.ThrowIfCancellationRequested(); }
                return Task.FromResult(new ChatResponse { Content = "ok", Model = req.Model, Status = ChatCompletionStatus.Completed, FinishReason = "stop" });
            });
            var code = await Program.RunAsync(cfg, cts.Token, () => provider);
            Assert.Equal(Program.ExitCancelled, code);
            Assert.Equal(2, calls);
            var json = Directory.GetFiles(outDir, "*.json").Single();
            var report = JsonSerializer.Deserialize<BenchmarkReport>(File.ReadAllText(json), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Assert.NotNull(report);
            Assert.Equal(2, report!.Runs.Count);
            Assert.Equal("c1", report.Runs[0].CaseId);
            Assert.Equal(TaskDisposition.Passed, report.Runs[0].TaskDisposition);
            Assert.Equal("c2", report.Runs[1].CaseId);
            Assert.Equal(TaskDisposition.Cancelled, report.Runs[1].TaskDisposition);
            Assert.Equal("Benchmark cancelled by user.", report.ExecutionError);
        }
        finally
        {
            File.Delete(fixturePath);
            if (Directory.Exists(outDir)) Directory.Delete(outDir, recursive: true);
        }
    }

    [Fact]
    public async Task Unsupported_Case_Not_Executed_And_Excluded()
    {
        var manifest = new BenchmarkFixtureManifest { SchemaVersion = "1", Suite = "s", Cases = [new BenchmarkCase { Id = "u1", Category = "streaming", Description = "unsupported", Prompt = "", Unsupported = true, UnsupportedReason = "Streaming/TTFT deferred in S2." }] };
        var cfg = new BenchmarkRunConfig { Models = ["m1"], Endpoint = "http://127.0.0.1:11434", Provider = "ollama", SuitePath = "s.json", Repetitions = 2, WarmupRuns = 1, TimeoutSeconds = 30, Temperature = 0.1, ContextWindow = 4096, KeepAlive = "15m", OutputDirectory = "out", Warm = true, Cold = true, VerifyCold = true };
        var provider = new FakeChatProvider((req, ct) => throw new InvalidOperationException("should not be called"));
        var residencyCalls = 0;
        var coldCalls = 0;
        var runs = await new BenchmarkExecutor(provider).ExecuteAsync(manifest, cfg,
            (model, ct) => { residencyCalls++; return Task.FromResult(new ResidencyState("warm", "loaded", "ps")); },
            (model, ct) => { coldCalls++; return Task.FromResult(new ColdStateResult("verified-cold", "unloaded")); },
            null, CancellationToken.None);
        Assert.Equal(2, runs.Count); // one per mode, no warmup/inference
        Assert.All(runs, run =>
        {
            Assert.Equal(TaskDisposition.Unsupported, run.TaskDisposition);
            Assert.True(run.Unsupported);
            Assert.Null(run.AutomatedValidationPassed);
            Assert.Equal("not-applicable", run.ObservedResidencyState);
        });
        Assert.Equal(0, provider.Calls);
        Assert.Equal(0, residencyCalls);
        Assert.Equal(0, coldCalls);
    }

    [Fact]
    public void Aggregator_Separates_Latency_And_Denominators()
    {
        var runs = new List<BenchmarkRunResult>
        {
            MakeRun("c1","instruction", TaskDisposition.Passed, transport:true, completed:true, automated:true, wall:100, tps:10),
            MakeRun("c1","instruction", TaskDisposition.Failed, transport:true, completed:true, automated:false, wall:200, tps:20),
            MakeRun("c1","instruction", TaskDisposition.InfrastructureFailure, transport:false, completed:false, automated:null, wall:5000, tps:null),
            MakeRun("c1","instruction", TaskDisposition.TimedOut, transport:false, completed:false, automated:null, wall:3000, tps:null, timedOut:true, cancelled:false),
            MakeRun("c1","instruction", TaskDisposition.ManualReviewRequired, transport:true, completed:true, automated:true, wall:150, tps:12, manual:true),
            MakeRun("c2","streaming", TaskDisposition.Unsupported, transport:false, completed:false, automated:null, wall:null, tps:null, unsupported:true),
        };
        var agg = new RunAggregator();
        var summary = agg.Summarize(runs).Single(s => s.CaseId == "c1");
        Assert.Equal(150, summary.SuccessfulWallClockMedianMs); // only successful transport/non-timeout/cancel
        Assert.Equal(4000, summary.FailedOrTimeoutWallClockMedianMs);
        Assert.Equal(3, summary.EligibleAutomatedDenominator); // passed/failed/manual-review(auto-pass) count as evaluated? manual has automated=true
        Assert.Equal(2, summary.EligibleTaskDenominator); // passed+failed only
        Assert.Equal(0, summary.UnsupportedCount);
        Assert.Equal(1, summary.ManualReviewRequiredCount);

        var totals = agg.Totals(runs);
        Assert.Equal(1, totals.Unsupported);
        Assert.Equal(1, totals.InfrastructureFailures);
        Assert.Equal(1, totals.TimedOut);
        Assert.Equal(1, totals.ManualReviewRequired);
        Assert.Equal(2, totals.EligibleTaskDenominator);
    }

    [Fact]
    public void ReportWriter_Escapes_Csv_And_RoundTrips_Json()
    {
        var runs = new List<BenchmarkRunResult> { MakeRun("c,1","instr", TaskDisposition.Failed, transport:true, completed:true, automated:false, wall:100, tps:1) with { Error = "line1\nline2,\"q\"" } };
        var agg = new RunAggregator();
        var report = new BenchmarkReport
        {
            SchemaVersion = "1.1",
            RunId = "r123",
            StartedAtUtc = DateTimeOffset.UtcNow,
            CompletedAtUtc = DateTimeOffset.UtcNow,
            Config = new BenchmarkRunConfig { Models = ["m"], Endpoint = "http://127.0.0.1:11434", Provider = "ollama", SuitePath = "s.json", Repetitions = 1, WarmupRuns = 0, TimeoutSeconds = 30, Temperature = 0.1, ContextWindow = 4096, KeepAlive = "15m", OutputDirectory = "out" },
            Environment = new EnvironmentSnapshot { CapturedAtUtc = DateTimeOffset.UtcNow, ProviderName = "ollama", ProviderEndpoint = "http://127.0.0.1:11434" },
            Runs = runs,
            Summaries = agg.Summarize(runs),
            CategorySummaries = agg.SummarizeCategories(runs),
            Totals = agg.Totals(runs)
        };
        var csv = BenchmarkReportWriter.BuildCsv(report);
        Assert.Contains("\"c,1\"", csv);
        Assert.Contains("\"line1\nline2,\"\"q\"\"\"", csv);

        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var roundTrip = JsonSerializer.Deserialize<BenchmarkReport>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(roundTrip);
        Assert.Equal(report.RunId, roundTrip!.RunId);
        Assert.Equal(report.Runs[0].Error, roundTrip.Runs[0].Error);
    }

    private static BenchmarkRunResult MakeRun(string caseId, string category, TaskDisposition disposition, bool transport, bool completed, bool? automated, double? wall, double? tps, bool manual=false, bool unsupported=false, bool timedOut=false, bool cancelled=false)
        => new()
        {
            RunId = "r",
            CaseId = caseId,
            Category = category,
            Model = "m",
            Provider = "ollama",
            TimestampUtc = DateTimeOffset.UtcNow,
            FixtureVersion = "1",
            Suite = "s",
            Repetition = 1,
            Mode = RunMode.Warm,
            RequestedMode = "warm",
            ObservedResidencyState = "unknown",
            EffectiveConfig = new BenchmarkEffectiveConfig { Endpoint = "http://127.0.0.1:11434", Temperature = 0.1, ContextWindow = 4096, KeepAlive = "15m", Concurrency = 1 },
            TransportSuccess = transport,
            GenerationCompleted = completed,
            AutomatedValidationPassed = automated,
            TaskValidationPassed = transport ? automated : null,
            TaskDisposition = disposition,
            ManualReviewRequired = manual,
            Unsupported = unsupported,
            InfrastructureFailure = disposition == TaskDisposition.InfrastructureFailure,
            TimedOut = timedOut,
            Cancelled = cancelled,
            WallClockMs = wall,
            TokensPerSecond = tps,
            Validations = []
        };
}
