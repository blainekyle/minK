using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace mink.Services
{
    public sealed record OllamaModelProfile(
        string ModelName,
        double? ParameterBillions,
        string ParameterSizeLabel,
        string QuantizationLevel,
        int? ReportedContextLength)
    {
        /// <summary>
        /// Sub-6.5B parameter models (e.g. 0.5B, 1.5B, 3B) are categorized as small/snippet models
        /// that strongly benefit from minK's Scoped Team Pipeline on medium and large documents.
        /// </summary>
        public bool IsSmallModel => ParameterBillions.HasValue && ParameterBillions.Value > 0 && ParameterBillions.Value < 6.5;
    }

    public class OllamaClient
    {
        private readonly HttpClient _httpClient;
        private readonly ConcurrentDictionary<string, OllamaModelProfile> _profileCache = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Optional provider returning the latest ModelCommissionedUtc map so newly commissioned models
        /// enjoy the 5-minute startup leniency window across both Single-Pass and Scoped Team turns.
        /// </summary>
        public Func<IReadOnlyDictionary<string, DateTimeOffset>?>? CommissionedModelsProvider { get; set; }

        private static readonly Regex TagParamBillionsRegex = new(
            @"(?:^|[:\-_])(\d+(?:\.\d+)?)([bBmM])(?:$|[:\-_qQ])",
            RegexOptions.Compiled);

        public OllamaClient(HttpClient? httpClient = null)
        {
            _httpClient = httpClient ?? new HttpClient
            {
                Timeout = TimeSpan.FromMinutes(10)
            };
        }

        public static string NormalizeBaseUrl(string baseUrl)
        {
            if (string.IsNullOrWhiteSpace(baseUrl))
                return "http://localhost:11434";

            string trimmed = baseUrl.Trim().TrimEnd('/');
            if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = "http://" + trimmed;
            }
            return trimmed;
        }

        public static double? TryParseParameterBillionsFromString(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;

            // Direct "7.6B" / "1.5B" / "500M" format from /api/show details.parameter_size
            var direct = Regex.Match(text.Trim(), @"^(\d+(?:\.\d+)?)\s*([bBmM])$");
            if (direct.Success &&
                double.TryParse(direct.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            {
                bool isMillions = direct.Groups[2].Value.Equals("m", StringComparison.OrdinalIgnoreCase);
                return isMillions ? val / 1000.0 : val;
            }

            // Fallback from model tag e.g. "qwen2.5-coder:1.5b-instruct-q4_K_M"
            var tagMatch = TagParamBillionsRegex.Match(text);
            if (tagMatch.Success &&
                double.TryParse(tagMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double tagVal))
            {
                bool isMillions = tagMatch.Groups[2].Value.Equals("m", StringComparison.OrdinalIgnoreCase);
                return isMillions ? tagVal / 1000.0 : tagVal;
            }

            return null;
        }

        public async Task<OllamaModelProfile> GetModelProfileAsync(
            string baseUrl,
            string modelName,
            CancellationToken ct = default)
        {
            string normUrl = NormalizeBaseUrl(baseUrl);
            string cacheKey = $"{normUrl}|{modelName}";
            if (_profileCache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }

            double? paramB = TryParseParameterBillionsFromString(modelName);
            string paramLabel = paramB.HasValue ? $"{paramB.Value:0.#}B" : "Unknown";
            string quant = "";
            int? maxCtx = null;

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(3));

                string payload = JsonSerializer.Serialize(new { model = modelName });
                using var req = new HttpRequestMessage(HttpMethod.Post, $"{normUrl}/api/show")
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                using var resp = await _httpClient.SendAsync(req, cts.Token).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    string json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;

                    if (root.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object)
                    {
                        if (details.TryGetProperty("parameter_size", out var psProp) && psProp.ValueKind == JsonValueKind.String)
                        {
                            string? ps = psProp.GetString();
                            if (!string.IsNullOrWhiteSpace(ps))
                            {
                                paramLabel = ps.Trim();
                                paramB = TryParseParameterBillionsFromString(ps) ?? paramB;
                            }
                        }
                        if (details.TryGetProperty("quantization_level", out var qProp) && qProp.ValueKind == JsonValueKind.String)
                        {
                            quant = qProp.GetString() ?? "";
                        }
                    }

                    if (root.TryGetProperty("model_info", out var modelInfo) && modelInfo.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in modelInfo.EnumerateObject())
                        {
                            if (prop.Name.EndsWith(".context_length", StringComparison.OrdinalIgnoreCase) &&
                                prop.Value.ValueKind == JsonValueKind.Number &&
                                prop.Value.TryGetInt32(out int ctxLen))
                            {
                                maxCtx = ctxLen;
                                break;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Keep tag-inferred fallback profile if server is unreachable or older version
            }

            var profile = new OllamaModelProfile(modelName, paramB, paramLabel, quant, maxCtx);
            if (paramB.HasValue || !string.IsNullOrEmpty(quant))
            {
                _profileCache[cacheKey] = profile;
            }
            return profile;
        }

        public async Task<bool> UnloadModelFromVramAsync(string baseUrl, string modelName, CancellationToken ct = default)
        {
            try
            {
                string payload = JsonSerializer.Serialize(new
                {
                    model = modelName,
                    prompt = "",
                    keep_alive = 0
                });
                using var req = new HttpRequestMessage(HttpMethod.Post, $"{NormalizeBaseUrl(baseUrl)}/api/generate")
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
                return resp.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }

        public async Task<(bool Reachable, List<string> Models, string? Error)> ProbeServerAsync(
            string baseUrl,
            CancellationToken ct = default)
        {
            var models = new List<string>();
            try
            {
                string url = $"{NormalizeBaseUrl(baseUrl)}/api/tags";
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(4));

                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                using var response = await _httpClient.SendAsync(request, cts.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return (false, models, $"HTTP {(int)response.StatusCode}");
                }

                string json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("models", out var modelsArr) &&
                    modelsArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in modelsArr.EnumerateArray())
                    {
                        if (item.TryGetProperty("name", out var nameProp) &&
                            nameProp.ValueKind == JsonValueKind.String)
                        {
                            string? name = nameProp.GetString();
                            if (!string.IsNullOrWhiteSpace(name))
                            {
                                models.Add(name);
                            }
                        }
                    }
                }

                return (true, models, null);
            }
            catch (Exception ex)
            {
                return (false, models, ex.Message);
            }
        }

        public async Task<bool> PingAsync(string baseUrl, CancellationToken ct = default)
        {
            var (reachable, _, _) = await ProbeServerAsync(baseUrl, ct).ConfigureAwait(false);
            return reachable;
        }

        public async Task<string> GenerateSingleAsync(
            string baseUrl,
            string model,
            string prompt,
            string system = "",
            double temperature = 0.2,
            int contextWindow = 8192,
            bool jsonFormat = false,
            string keepAlive = "5m",
            Action<string>? onPartialProgress = null,
            CancellationToken ct = default,
            Action<string>? onWaitingForAgent = null)
        {
            var sb = new StringBuilder(2048);
            await foreach (string tok in StreamGenerateAsync(
                baseUrl, model, prompt, system, temperature, contextWindow, jsonFormat, keepAlive, ct, onWaitingForAgent).ConfigureAwait(false))
            {
                sb.Append(tok);
                onPartialProgress?.Invoke(sb.ToString());
            }
            return sb.ToString();
        }

        public async IAsyncEnumerable<string> StreamGenerateAsync(
            string baseUrl,
            string model,
            string prompt,
            string system = "",
            double temperature = 0.2,
            int contextWindow = 8192,
            bool jsonFormat = false,
            string keepAlive = "5m",
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default,
            Action<string>? onWaitingForAgent = null)
        {
            object payload = jsonFormat
                ? new
                {
                    model,
                    prompt,
                    system,
                    format = "json",
                    stream = true,
                    keep_alive = string.IsNullOrWhiteSpace(keepAlive) ? "5m" : keepAlive,
                    options = new { temperature, num_ctx = contextWindow }
                }
                : new
                {
                    model,
                    prompt,
                    system,
                    stream = true,
                    keep_alive = string.IsNullOrWhiteSpace(keepAlive) ? "5m" : keepAlive,
                    options = new { temperature, num_ctx = contextWindow }
                };

            string jsonBody = JsonSerializer.Serialize(payload);
            string normBase = NormalizeBaseUrl(baseUrl);
            string endpoint = $"{normBase}/api/generate";

            using var response = await ModelWarmupCoordinator.SendWithCommissioningLeniencyAsync(
                _httpClient,
                () => new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
                },
                normBase,
                model,
                CommissionedModelsProvider?.Invoke(),
                onWaitingStatus: onWaitingForAgent,
                ct: ct).ConfigureAwait(false);

            using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096);

            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line == null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                string? token = null;
                using (var doc = JsonDocument.Parse(line))
                {
                    if (doc.RootElement.TryGetProperty("response", out var respProp))
                    {
                        token = respProp.GetString();
                    }
                }

                if (!string.IsNullOrEmpty(token))
                {
                    yield return token;
                }
            }
        }
    }
}
