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
        var baseName = $"benchmark-{stamp}-{safeModel}";

        var jsonPath = Path.Combine(outputDirectory, baseName + ".json");
        var csvPath = Path.Combine(outputDirectory, baseName + ".csv");
        var mdPath = Path.Combine(outputDirectory, baseName + ".summary.md");

        File.WriteAllText(jsonPath, JsonSerializer.Serialize(report, JsonOptions));
        File.WriteAllText(csvPath, BuildCsv(report));
        File.WriteAllText(mdPath, BuildMarkdownSummary(report));

        return new BenchmarkReportPaths(jsonPath, csvPath, mdPath);
    }

    public static string BuildCsv(BenchmarkReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("run_id,timestamp_utc,provider,model,case_id,category,mode,cold_state,repetition,transport_success,generation_completed,task_validation_passed,manual_review_required,completion_status,finish_reason,wall_clock_ms,provider_total_ms,load_ms,prompt_eval_ms,eval_ms,prompt_tokens,completion_tokens,tokens_per_sec,cancelled,timed_out,error");
        foreach (var r in report.Runs)
        {
            string[] cols =
            [
                r.RunId, r.TimestampUtc.ToString("O"), r.Provider, r.Model, r.CaseId, r.Category, r.Mode.ToString(), r.ColdState, r.Repetition.ToString(CultureInfo.InvariantCulture),
                B(r.TransportSuccess), B(r.GenerationCompleted), B(r.TaskValidationPassed), B(r.ManualReviewRequired),
                r.CompletionStatus ?? "", r.FinishReason ?? "",
                N(r.WallClockMs), N(r.ProviderTotalMs), N(r.LoadMs), N(r.PromptEvalMs), N(r.EvalMs),
                N(r.PromptTokens), N(r.CompletionTokens), N(r.TokensPerSecond),
                B(r.Cancelled), B(r.TimedOut), r.Error ?? ""
            ];
            sb.AppendLine(string.Join(",", cols.Select(EscapeCsv)));
        }
        return sb.ToString();
    }

    public static string BuildMarkdownSummary(BenchmarkReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Benchmark Summary");
        sb.AppendLine();
        sb.AppendLine($"- Run ID: `{report.RunId}`");
        sb.AppendLine($"- Started (UTC): `{report.StartedAtUtc:O}`");
        sb.AppendLine($"- Provider: `{report.Config.Provider}` endpoint `{report.Config.Endpoint}`");
        sb.AppendLine($"- Models: `{string.Join(", ", report.Config.Models)}`");
        sb.AppendLine($"- Suite: `{report.Config.SuitePath}` (schema {report.Runs.FirstOrDefault()?.FixtureVersion ?? "n/a"})");
        sb.AppendLine($"- Modes: warm={report.Config.Warm} cold={report.Config.Cold} warmups={report.Config.WarmupRuns} repetitions={report.Config.Repetitions}");
        sb.AppendLine();
        sb.AppendLine("## Environment");
        sb.AppendLine();
        sb.AppendLine($"- OS: {report.Environment.Os ?? "unavailable"}");
        sb.AppendLine($"- CPU: {report.Environment.Cpu ?? "unavailable"}");
        sb.AppendLine($"- Logical processors: {report.Environment.LogicalProcessors?.ToString() ?? "unavailable"}");
        sb.AppendLine($"- RAM total/available GB: {Fmt(report.Environment.TotalRamGb)}/{Fmt(report.Environment.AvailableRamGb)}");
        sb.AppendLine($"- .NET: {report.Environment.DotnetRuntime ?? "unavailable"}");
        sb.AppendLine($"- Provider version: {report.Environment.ProviderVersion ?? "unavailable"}");
        foreach (var m in report.Environment.Models)
            sb.AppendLine($"- Model `{m.Name}`: loaded={m.Loaded?.ToString().ToLowerInvariant() ?? "unknown"} params={m.ParameterSize ?? "n/a"} quant={m.Quantization ?? "n/a"} placement={m.ProcessorPlacement ?? "unavailable"}");
        sb.AppendLine();
        sb.AppendLine("## Totals");
        sb.AppendLine();
        sb.AppendLine($"- Runs: {report.Totals.TotalRuns}; transport success: {report.Totals.TransportSuccesses}; generation completed: {report.Totals.GenerationCompleted}");
        sb.AppendLine($"- Task validation passed/failed: {report.Totals.TaskValidationPassed}/{report.Totals.TaskValidationFailed}; manual review required: {report.Totals.ManualReviewRequired}; unsupported: {report.Totals.Unsupported}");
        sb.AppendLine($"- Cancelled: {report.Totals.Cancelled}; timed out: {report.Totals.TimedOut}");
        sb.AppendLine();
        sb.AppendLine("## Per-case Summary");
        sb.AppendLine();
        sb.AppendLine("| Case | Category | Model | Mode | Samples | Transport OK | Completed | Task Pass/Fail | Manual | Wall ms median/min/max | Tok/s median/min/max |");
        sb.AppendLine("|---|---|---|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var s in report.Summaries)
        {
            sb.AppendLine($"| {s.CaseId} | {s.Category} | {s.Model} | {s.Mode} | {s.SampleCount} | {s.TransportSuccessCount} | {s.GenerationCompletedCount} | {s.TaskValidationPassCount}/{s.TaskValidationFailCount} | {s.ManualReviewCount} | {Fmt(s.WallClockMedianMs)}/{Fmt(s.WallClockMinMs)}/{Fmt(s.WallClockMaxMs)} | {Fmt(s.TokensPerSecondMedian)}/{Fmt(s.TokensPerSecondMin)}/{Fmt(s.TokensPerSecondMax)} |");
        }
        sb.AppendLine();
        sb.AppendLine("## Notes");
        sb.AppendLine();
        sb.AppendLine("- Deterministic checks do not establish complete semantic correctness. Review raw JSON outputs for manual-review cases.");
        sb.AppendLine("- Missing metrics are reported as unavailable/null, not zero.");
        return sb.ToString();
    }

    public static string EscapeCsv(string value)
    {
        if (value.Contains('"') || value.Contains(',') || value.Contains('\n') || value.Contains('\r'))
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
    }

    private static string B(bool? value) => value.HasValue ? (value.Value ? "true" : "false") : "";
    private static string N(double? value) => value.HasValue ? value.Value.ToString("0.###", CultureInfo.InvariantCulture) : "";
    private static string N(int? value) => value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "";
    private static string Fmt(double? value) => value.HasValue ? value.Value.ToString("0.###", CultureInfo.InvariantCulture) : "n/a";
    private static string Sanitize(string value)
    {
        var chars = value.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-').ToArray();
        return new string(chars).Trim('-');
    }
}

public sealed record BenchmarkReportPaths(string JsonPath, string CsvPath, string SummaryPath);
