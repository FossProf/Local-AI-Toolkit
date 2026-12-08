using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using LocalAI.Benchmarks.Execution;
using LocalAI.Benchmarks.Model;
using Microsoft.Win32;

namespace LocalAI.Benchmarks.Diagnostics;

public sealed class OllamaDiagnostics
{
    private readonly HttpClient _http;
    private readonly Uri _endpoint;

    public OllamaDiagnostics(Uri endpoint, HttpClient? httpClient = null)
    {
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        _http = httpClient ?? new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
    }

    public async Task<EnvironmentSnapshot> CaptureAsync(IReadOnlyList<string> models, CancellationToken cancellationToken)
    {
        string? version = null;
        try
        {
            using var doc = await GetJsonAsync(new Uri(_endpoint, "api/version"), cancellationToken);
            if (doc.RootElement.TryGetProperty("version", out var v)) version = v.GetString();
        }
        catch { }

        var psModels = await TryGetPsModelsAsync(cancellationToken);
        var modelInfos = new List<ModelRuntimeInfo>();
        foreach (var model in models.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            modelInfos.Add(await CaptureModelAsync(model, psModels, cancellationToken));
        }

        var (totalRamGb, availRamGb) = TryGetMemoryGb();
        return new EnvironmentSnapshot
        {
            CapturedAtUtc = DateTimeOffset.UtcNow,
            Os = RuntimeInformation.OSDescription,
            Cpu = TryGetCpuName(),
            LogicalProcessors = Environment.ProcessorCount,
            TotalRamGb = totalRamGb,
            AvailableRamGb = availRamGb,
            DotnetRuntime = RuntimeInformation.FrameworkDescription,
            ProviderName = "ollama",
            ProviderVersion = version,
            ProviderEndpoint = _endpoint.ToString(),
            Models = modelInfos,
            Notes = "Model allocation/loaded state are best-effort runtime diagnostics from Ollama /api/show and /api/ps. RAM values are OS-level, not process peak. GPU placement/VRAM reported only when runtime exposes it."
        };
    }

    public async Task<ModelRuntimeInfo> CaptureModelAsync(string model, Dictionary<string, JsonElement>? psModels, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync(new Uri(_endpoint, "api/show"), new { model }, cancellationToken);
            var raw = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new ModelRuntimeInfo { Name = model, Loaded = psModels?.ContainsKey(model), RawDetails = $"api/show {(int)response.StatusCode}: {Trim(raw, 400)}" };

            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            string? parameterSize = null;
            string? quant = null;
            if (root.TryGetProperty("details", out var details))
            {
                if (details.TryGetProperty("parameter_size", out var ps)) parameterSize = ps.GetString();
                if (details.TryGetProperty("quantization_level", out var q)) quant = q.GetString();
            }
            long? sizeBytes = root.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out var sb) ? sb : null;

            long? vramBytes = null;
            string? placement = null;
            bool? loaded = psModels?.ContainsKey(model);
            if (psModels is not null && psModels.TryGetValue(model, out var psEntry))
            {
                loaded = true;
                if (psEntry.TryGetProperty("size_vram", out var vram) && vram.TryGetInt64(out var vb)) vramBytes = vb;
                if (psEntry.TryGetProperty("size", out var mem) && mem.TryGetInt64(out var mb))
                {
                    placement = vramBytes.HasValue && vramBytes.Value > 0 ? $"vram={vramBytes.Value}B;ram={mb}B" : $"ram={mb}B";
                }
            }

            return new ModelRuntimeInfo
            {
                Name = model,
                Loaded = loaded,
                ParameterSize = parameterSize,
                Quantization = quant,
                SizeBytes = sizeBytes,
                VramBytes = vramBytes,
                ProcessorPlacement = placement,
                RawDetails = Trim(raw, 1200)
            };
        }
        catch (Exception ex)
        {
            return new ModelRuntimeInfo { Name = model, Loaded = psModels?.ContainsKey(model), RawDetails = ex.Message };
        }
    }

    public async Task<Dictionary<string, JsonElement>?> TryGetPsModelsAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var doc = await GetJsonAsync(new Uri(_endpoint, "api/ps"), cancellationToken);
            if (!doc.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array) return null;
            var dict = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in models.EnumerateArray())
            {
                if (item.TryGetProperty("name", out var name))
                {
                    var n = name.GetString();
                    if (!string.IsNullOrWhiteSpace(n)) dict[n] = item.Clone();
                }
            }
            return dict;
        }
        catch { return null; }
    }

    public async Task<bool?> IsLoadedAsync(string model, CancellationToken cancellationToken)
    {
        var models = await TryGetPsModelsAsync(cancellationToken);
        if (models is null) return null;
        return models.ContainsKey(model);
    }

    public async Task<ColdStateResult> TryPrepareColdAsync(string model, bool verify, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync(new Uri(_endpoint, "api/generate"), new { model, prompt = "", keep_alive = 0 }, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new ColdStateResult("unverified", $"unload request failed: {(int)response.StatusCode} {Trim(body, 200)}");

            if (!verify) return new ColdStateResult("requested-unverified", "unload requested; verification disabled");

            await Task.Delay(750, cancellationToken);
            var loaded = await IsLoadedAsync(model, cancellationToken);
            return loaded switch
            {
                false => new ColdStateResult("verified-cold", "model not listed in /api/ps after unload"),
                true => new ColdStateResult("unverified", "model still listed in /api/ps after unload"),
                null => new ColdStateResult("unverified", "could not verify /api/ps")
            };
        }
        catch (Exception ex)
        {
            return new ColdStateResult("unverified", ex.Message);
        }
    }

    private async Task<JsonDocument> GetJsonAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(uri, cancellationToken);
        response.EnsureSuccessStatusCode();
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private static string? TryGetCpuName()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var name = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string;
                return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            }
        }
        catch { }
        return Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER");
    }

    private static (double? TotalGb, double? AvailableGb) TryGetMemoryGb()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var status = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(status))
                {
                    return (status.ullTotalPhys / 1024d / 1024d / 1024d, status.ullAvailPhys / 1024d / 1024d / 1024d);
                }
            }
        }
        catch { }

        try
        {
            var gc = GC.GetGCMemoryInfo();
            if (gc.TotalAvailableMemoryBytes > 0)
                return (gc.TotalAvailableMemoryBytes / 1024d / 1024d / 1024d, null);
        }
        catch { }

        return (null, null);
    }

    private static string Trim(string value, int max) => value.Length <= max ? value : value[..max] + "...";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private sealed class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);
}
