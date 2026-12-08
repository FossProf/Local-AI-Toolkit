using System.Globalization;
using System.Text;
using System.Text.Json;
using LocalAI.Benchmarks.Model;

namespace LocalAI.Benchmarks.Reporting;

public sealed class BenchmarkReportWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public BenchmarkReportPaths Write(BenchmarkReport report, string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var stamp = report.StartedAtUtc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var safeModel = Sanitize(report.Config.Models.Count == 1 ? report.Config.Models[0] : "multi-model");
        var baseName = $"benchmark-{stamp}-{safeModel}-{report.RunId}";

        var jsonPath = Path.GetFullPath(Path.Combine(outputDirectory, baseName + ".json"));
        var csvPath = Path.GetFullPath(Path.Combine(outputDirectory, baseName + ".csv"));
        var mdPath = Path.GetFullPath(Path.Combine(outputDirectory, baseName + ".summary.md"));

        WriteTextNoOverwrite(jsonPath, JsonSerializer.Serialize(report, JsonOptions));
        WriteTextNoOverwrite(csvPath, BuildCsv(report));
        WriteTextNoOverwrite(mdPath, BuildMarkdownSummary(report));

        return new BenchmarkReportPaths(jsonPath, csvPath, mdPath);
    }

    internal static void WriteTextNoOverwrite(string path, string content)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }

    public static string BuildCsv(BenchmarkReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("run_id,timestamp_utc,provider,model,case_id,category,mode,requested_mode,observed_residency_state,is_warmup,repetition,transport_success,generation_completed,automated_validation_passed,task_disposition,manual_review_required,unsupported,infrastructure_failure,completion_status,finish_reason,wall_clock_ms,provider_total_ms,load_ms,prompt_eval_ms,eval_ms,prompt_tokens,completion_tokens,tokens_per_sec,cancelled,timed_out,error,residency_evidence");
        foreach (var r in report.Runs)
        {
            string[] cols =
            [
                r.RunId,
                r.TimestampUtc.ToString("O", CultureInfo.InvariantCulture),
                r.Provider,
                r.Model,
                r.CaseId,
                r.Category,
                r.Mode.ToString(),
                r.RequestedMode,
                r.ObservedResidencyState,
                B(r.IsWarmup),
                r.Repetition.ToString(CultureInfo.InvariantCulture),
                B(r.TransportSuccess),
                B(r.GenerationCompleted),
                B(r.AutomatedValidationPassed),
                r.TaskDisposition.ToString(),
                B(r.ManualReviewRequired),
                B(r.Unsupported),
                B(r.InfrastructureFailure),
                r.CompletionStatus ?? "",
                r.FinishReason ?? "",
                N(r.WallClockMs),
                N(r.ProviderTotalMs),
                N(r.LoadMs),
                N(r.PromptEvalMs),
                N(r.EvalMs),
                N(r.PromptTokens),
                N(r.CompletionTokens),
                N(r.TokensPerSecond),
                B(r.Cancelled),
                B(r.TimedOut),
                r.Error ?? "",
                r.ResidencyEvidence ?? ""
            ];
            sb.AppendLine(string.Join(",", cols.Select(EscapeCsv)));
        }

        return sb.ToString();
    }

    public static string BuildMarkdownSummary(BenchmarkReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Benchmark Summary");
        sb.AppendLine();
        sb.AppendLine($"- Run ID: `{report.RunId}`");
        sb.AppendLine($"- Started (UTC): `{report.StartedAtUtc:O}`");
        sb.AppendLine($"- Completed (UTC): `{report.CompletedAtUtc:O}`");
        sb.AppendLine($"- Provider: `{report.Config.Provider}` endpoint `{report.Config.Endpoint}`");
        sb.AppendLine($"- Models: `{string.Join(", ", report.Config.Models)}`");
        sb.AppendLine($"- Suite: `{report.Config.SuitePath}` (schema {report.Runs.FirstOrDefault()?.FixtureVersion ?? "n/a"})");
        sb.AppendLine($"- Modes: warm={report.Config.Warm} cold={report.Config.Cold} warmups={report.Config.WarmupRuns} repetitions={report.Config.Repetitions}");
        sb.AppendLine($"- Inference config: temp={report.Config.Temperature.ToString(CultureInfo.InvariantCulture)} ctx={report.Config.ContextWindow} max_tokens={report.Config.MaxOutputTokens?.ToString(CultureInfo.InvariantCulture) ?? "case/default"} keep_alive={report.Config.KeepAlive} timeout_s={report.Config.TimeoutSeconds}");
        if (!string.IsNullOrWhiteSpace(report.ExecutionError))
        {
            sb.AppendLine($"- Execution error: `{report.ExecutionError}`");
        }
        sb.AppendLine();
        sb.AppendLine("## Environment");
        sb.AppendLine();
        sb.AppendLine($"- OS: {report.Environment.Os ?? "unavailable"}");
        sb.AppendLine($"- CPU: {report.Environment.Cpu ?? "unavailable"}");
        sb.AppendLine($"- Logical processors: {report.Environment.LogicalProcessors?.ToString(CultureInfo.InvariantCulture) ?? "unavailable"}");
        sb.AppendLine($"- RAM total/available GB: {Fmt(report.Environment.TotalRamGb)}/{Fmt(report.Environment.AvailableRamGb)}");
        sb.AppendLine($"- .NET: {report.Environment.DotnetRuntime ?? "unavailable"}");
        sb.AppendLine($"- Provider version: {report.Environment.ProviderVersion ?? "unavailable"}");
        foreach (var m in report.Environment.Models)
        {
            sb.AppendLine($"- Model `{m.Name}`: loaded={m.Loaded?.ToString().ToLowerInvariant() ?? "unknown"} params={m.ParameterSize ?? "n/a"} quant={m.Quantization ?? "n/a"} placement={m.ProcessorPlacement ?? "unavailable"}");
        }
        sb.AppendLine();
        sb.AppendLine("## Totals");
        sb.AppendLine();
        sb.AppendLine($"- Runs: {report.Totals.TotalRuns}; measured: {report.Totals.MeasuredRuns}; warmups: {report.Totals.WarmupRuns}");
        sb.AppendLine($"- Transport success: {report.Totals.TransportSuccesses}; generation completed: {report.Totals.GenerationCompleted}");
        sb.AppendLine($"- Automated validation pass/fail: {report.Totals.AutomatedValidationPassed}/{report.Totals.AutomatedValidationFailed} (denominator={report.Totals.EligibleAutomatedDenominator})");
        sb.AppendLine($"- Task pass/fail: {report.Totals.TaskPassed}/{report.Totals.TaskFailed} (denominator={report.Totals.EligibleTaskDenominator})");
        sb.AppendLine($"- Manual review required: {report.Totals.ManualReviewRequired}; unsupported: {report.Totals.Unsupported}; unevaluated: {report.Totals.Unevaluated}");
        sb.AppendLine($"- Infrastructure failures: {report.Totals.InfrastructureFailures}; cancelled: {report.Totals.Cancelled}; timed out: {report.Totals.TimedOut}");
        sb.AppendLine();
        sb.AppendLine("## Per-category Summary");
        sb.AppendLine();
        sb.AppendLine("| Category | Model | Mode | Measured | Task Pass/Fail | Manual | Unsupported | Unevaluated | Infra | Task Rate | Auto Rate |");
        sb.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var s in report.CategorySummaries)
        {
            sb.AppendLine($"| {s.Category} | {s.Model} | {s.Mode} | {s.MeasuredCount} | {s.TaskPassedCount}/{s.TaskFailedCount} | {s.ManualReviewRequiredCount} | {s.UnsupportedCount} | {s.UnevaluatedCount} | {s.InfrastructureFailureCount} | {FmtRate(s.TaskPassRate)} | {FmtRate(s.AutomatedValidationPassRate)} |");
        }
        sb.AppendLine();
        sb.AppendLine("## Per-case Summary");
        sb.AppendLine();
        sb.AppendLine("| Case | Category | Model | Mode | Samples | Task Pass/Fail | Manual | Unsupported | Unevaluated | Infra | Wall ms median/min/max (ok) | Tok/s median/min/max |");
        sb.AppendLine("|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var s in report.Summaries)
        {
            sb.AppendLine($"| {s.CaseId} | {s.Category} | {s.Model} | {s.Mode} | {s.MeasuredCount} | {s.TaskPassedCount}/{s.TaskFailedCount} | {s.ManualReviewRequiredCount} | {s.UnsupportedCount} | {s.UnevaluatedCount} | {s.InfrastructureFailureCount} | {Fmt(s.SuccessfulWallClockMedianMs)}/{Fmt(s.SuccessfulWallClockMinMs)}/{Fmt(s.SuccessfulWallClockMaxMs)} | {Fmt(s.TokensPerSecondMedian)}/{Fmt(s.TokensPerSecondMin)}/{Fmt(s.TokensPerSecondMax)} |");
        }
        sb.AppendLine();
        sb.AppendLine("## Notes");
        sb.AppendLine();
        sb.AppendLine("- Deterministic checks do not establish complete semantic correctness. Manual-review cases are not final semantic passes.");
        sb.AppendLine("- Missing metrics are reported as unavailable/null, not zero.");
        sb.AppendLine("- Latency stats above use successful measured runs only; failed/timeout durations are tracked separately in JSON.");
        return sb.ToString();
    }

    public static string EscapeCsv(string value)
    {
        if (value.Contains('"') || value.Contains(',') || value.Contains('\n') || value.Contains('\r'))
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        return value;
    }

    private static string B(bool? value) => value.HasValue ? (value.Value ? "true" : "false") : "";
    private static string N(double? value) => value.HasValue ? value.Value.ToString("0.###", CultureInfo.InvariantCulture) : "";
    private static string N(int? value) => value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "";
    private static string Fmt(double? value) => value.HasValue ? value.Value.ToString("0.###", CultureInfo.InvariantCulture) : "n/a";
    private static string FmtRate(double? value) => value.HasValue ? value.Value.ToString("0.###", CultureInfo.InvariantCulture) : "n/a";
    private static string Sanitize(string value)
    {
        var chars = value.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-').ToArray();
        var sanitized = new string(chars).Trim('-');
        return string.IsNullOrWhiteSpace(sanitized) ? "run" : sanitized;
    }
}

public sealed record BenchmarkReportPaths(string JsonPath, string CsvPath, string SummaryPath);
