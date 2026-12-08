using LocalAI.Benchmarks.Model;

namespace LocalAI.Benchmarks.Cli;

public sealed record CliParseResult(BenchmarkRunConfig? Config, bool ShowHelp, string? Error)
{
    public static CliParseResult Help() => new(null, true, null);
    public static CliParseResult Fail(string error) => new(null, false, error);
    public static CliParseResult Ok(BenchmarkRunConfig config) => new(config, false, null);
}

public static class BenchmarkCli
{
    public static string HelpText => """
LocalAI.Benchmarks - repeatable local model benchmark harness

Usage:
  dotnet run --project tools/LocalAI.Benchmarks/LocalAI.Benchmarks.csproj -- [options]

Options:
  --model <name>              Model name (repeatable or comma-separated). Default: qwen2.5:7b
  --endpoint <url>            Provider endpoint. Default: http://127.0.0.1:11434
  --provider <name>           Provider id. Default: ollama
  --suite <path>              Fixture JSON path. Default: tools/LocalAI.Benchmarks/Fixtures/core-quality-v1.json
  --case <id>                 Case id filter (repeatable or comma-separated). Default: all
  --repetitions <n>           Measured repetitions per case/mode. Default: 2
  --warmups <n>               Warmup runs per model (warm mode). Default: 1
  --timeout-seconds <n>       Per-request timeout. Default: 120
  --temperature <n>           Temperature. Default: 0.1
  --context-window <n>        Context window (num_ctx). Default: 4096
  --max-output-tokens <n>     Max output tokens (num_predict). Default: suite/case-defined
  --keep-alive <value>        Keep-alive (e.g. 0, 30s, 15m). Default: 15m
  --output-dir <path>         Output directory. Default: BenchmarkResults
  --mode <warm|cold|both>     Execution mode. Default: warm
  --verify-cold               Verify cold state via runtime diagnostics when supported
  --help                      Show help

Notes:
  - No automatic model download/comparison.
  - Cold mode is opt-in and may unload the selected model, affecting other local consumers.
  - Raw outputs are preserved in JSON; deterministic checks are not full semantic validation.
""";

    public static CliParseResult Parse(string[] args)
    {
        try
        {
            return ParseCore(args);
        }
        catch (ArgumentException ex)
        {
            return CliParseResult.Fail(ex.Message);
        }
    }

    private static CliParseResult ParseCore(string[] args)
    {
        var models = new List<string>();
        var cases = new List<string>();
        string endpoint = "http://127.0.0.1:11434";
        string provider = "ollama";
        string suite = Path.Combine("tools", "LocalAI.Benchmarks", "Fixtures", "core-quality-v1.json");
        int repetitions = 2;
        int warmups = 1;
        int timeout = 120;
        double temperature = 0.1;
        int contextWindow = 4096;
        int? maxOutputTokens = null;
        string keepAlive = "15m";
        string outputDir = "BenchmarkResults";
        string mode = "warm";
        bool verifyCold = false;

        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--help":
                case "-h":
                    return CliParseResult.Help();
                case "--model":
                    models.AddRange(SplitValues(Next(args, ref i, arg)));
                    break;
                case "--endpoint":
                    endpoint = Next(args, ref i, arg);
                    break;
                case "--provider":
                    provider = Next(args, ref i, arg);
                    break;
                case "--suite":
                    suite = Next(args, ref i, arg);
                    break;
                case "--case":
                    cases.AddRange(SplitValues(Next(args, ref i, arg)));
                    break;
                case "--repetitions":
                    repetitions = ParseInt(Next(args, ref i, arg), arg, min: 1);
                    break;
                case "--warmups":
                    warmups = ParseInt(Next(args, ref i, arg), arg, min: 0);
                    break;
                case "--timeout-seconds":
                    timeout = ParseInt(Next(args, ref i, arg), arg, min: 1);
                    break;
                case "--temperature":
                    temperature = ParseDouble(Next(args, ref i, arg), arg, min: 0);
                    break;
                case "--context-window":
                    contextWindow = ParseInt(Next(args, ref i, arg), arg, min: 1);
                    break;
                case "--max-output-tokens":
                    maxOutputTokens = ParseInt(Next(args, ref i, arg), arg, min: 1);
                    break;
                case "--keep-alive":
                    keepAlive = Next(args, ref i, arg);
                    break;
                case "--output-dir":
                    outputDir = Next(args, ref i, arg);
                    break;
                case "--mode":
                    mode = Next(args, ref i, arg).Trim().ToLowerInvariant();
                    break;
                case "--verify-cold":
                    verifyCold = true;
                    break;
                default:
                    if (arg.StartsWith("-", StringComparison.Ordinal))
                        return CliParseResult.Fail($"Unknown argument: {arg}");
                    return CliParseResult.Fail($"Unexpected argument: {arg}");
            }
        }

        if (models.Count == 0) models.Add("qwen2.5:7b");
        models = models.Select(m => m.Trim()).Where(m => m.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        cases = cases.Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var endpointUri))
            return CliParseResult.Fail($"Invalid --endpoint value '{endpoint}'.");
        if (!string.Equals(provider, "ollama", StringComparison.OrdinalIgnoreCase))
            return CliParseResult.Fail($"Unsupported provider '{provider}'. S2 supports only 'ollama'.");

        bool warm = mode is "warm" or "both";
        bool cold = mode is "cold" or "both";
        if (!warm && !cold) return CliParseResult.Fail("Invalid --mode. Use warm, cold, or both.");
        if (cold && !verifyCold)
        {
            // allowed: explicit cold mode is opt-in; verification is separate.
        }

        if (models.Count == 0)
        {
            return CliParseResult.Fail("At least one --model is required.");
        }
        if (string.IsNullOrWhiteSpace(suite))
        {
            return CliParseResult.Fail("--suite is required.");
        }
        if (string.IsNullOrWhiteSpace(outputDir))
        {
            return CliParseResult.Fail("--output-dir is required.");
        }

        var config = new BenchmarkRunConfig
        {
            Models = models,
            Endpoint = endpointUri.ToString(),
            Provider = provider.ToLowerInvariant(),
            SuitePath = suite,
            CaseIds = cases.Count == 0 ? null : cases,
            Repetitions = repetitions,
            WarmupRuns = warmups,
            TimeoutSeconds = timeout,
            Temperature = temperature,
            ContextWindow = contextWindow,
            MaxOutputTokens = maxOutputTokens,
            KeepAlive = keepAlive,
            OutputDirectory = outputDir,
            Cold = cold,
            Warm = warm,
            VerifyCold = verifyCold
        };

        try
        {
            var keepAliveValue = Execution.BenchmarkExecutor.ParseKeepAlive(keepAlive);
            if (warm && keepAliveValue == TimeSpan.Zero)
            {
                return CliParseResult.Fail("Incompatible configuration: --mode warm (or both) cannot be used with --keep-alive 0 because it requests immediate unload. Use --mode cold or a non-zero keep-alive.");
            }
        }
        catch (ArgumentException ex)
        {
            return CliParseResult.Fail(ex.Message);
        }

        return CliParseResult.Ok(config);
    }

    private static string Next(string[] args, ref int i, string name)
    {
        if (i + 1 >= args.Length) throw new ArgumentException($"Missing value for {name}.");
        i++;
        return args[i];
    }

    private static IEnumerable<string> SplitValues(string value)
        => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static int ParseInt(string value, string name, int min)
    {
        if (!int.TryParse(value, out var parsed) || parsed < min)
            throw new ArgumentException($"Invalid value for {name}: '{value}'. Expected integer >= {min}.");
        return parsed;
    }

    private static double ParseDouble(string value, string name, double min)
    {
        if (!double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) || parsed < min)
            throw new ArgumentException($"Invalid value for {name}: '{value}'. Expected number >= {min}.");
        return parsed;
    }
}
