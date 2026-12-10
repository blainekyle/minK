using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace mink.Services
{
    /// <summary>
    /// Tracks model commissioning timestamps (written by minK COAT, minK Settings, or inferred from
    /// Ollama's /api/tags modified_at metadata) and provides a 5-minute startup leniency window.
    /// When a freshly commissioned model is still loading into VRAM or initializing its runner and
    /// returns HTTP 500 / 502 / 503 / 504 / 404 or transient connection resets, requests stay queued
    /// with "Waiting for agent to come online..." instead of surfacing a premature 500 error.
    /// </summary>
    public static class ModelWarmupCoordinator
    {
        public const string WaitingForAgentMessage = "Waiting for agent to come online...";

        public static readonly TimeSpan DefaultLeniencyWindow = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan DefaultRetryInterval = TimeSpan.FromSeconds(2.5);

        public static string StripLatestSuffix(string? modelName)
        {
            if (string.IsNullOrWhiteSpace(modelName)) return "";
            string trimmed = modelName.Trim();
            return trimmed.EndsWith(":latest", StringComparison.OrdinalIgnoreCase)
                ? trimmed[..^":latest".Length]
                : trimmed;
        }

        public static bool ModelNamesMatch(string? a, string? b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            if (string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
            return string.Equals(StripLatestSuffix(a), StripLatestSuffix(b), StringComparison.OrdinalIgnoreCase);
        }

        public static DateTimeOffset? LookupCommissionedTimestamp(
            string? modelName,
            IReadOnlyDictionary<string, DateTimeOffset>? commissionedMap)
        {
            if (string.IsNullOrWhiteSpace(modelName) || commissionedMap == null || commissionedMap.Count == 0)
            {
                return null;
            }

            DateTimeOffset? newest = null;
            foreach (var kvp in commissionedMap)
            {
                if (ModelNamesMatch(kvp.Key, modelName))
                {
                    if (!newest.HasValue || kvp.Value > newest.Value)
                    {
                        newest = kvp.Value;
                    }
                }
            }
            return newest;
        }

        public static bool IsTimestampWithinLeniencyWindow(
            DateTimeOffset? commissionedUtc,
            DateTimeOffset nowUtc,
            TimeSpan? leniencyWindow = null)
        {
            if (!commissionedUtc.HasValue) return false;
            TimeSpan window = leniencyWindow ?? DefaultLeniencyWindow;
            TimeSpan age = nowUtc - commissionedUtc.Value;
            // Allow minor clock skew (-2 minutes) up to the configured leniency window (default 5 minutes)
            return age >= TimeSpan.FromMinutes(-2) && age <= window;
        }

        public static Dictionary<string, DateTimeOffset> ReadCommissionedMapFromSettingsElement(JsonElement root)
        {
            var map = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
            if (root.ValueKind != JsonValueKind.Object) return map;

            if (root.TryGetProperty("ModelCommissionedUtc", out var prop) && prop.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in prop.EnumerateObject())
                {
                    if (string.IsNullOrWhiteSpace(entry.Name)) continue;
                    if (entry.Value.ValueKind == JsonValueKind.String &&
                        DateTimeOffset.TryParse(entry.Value.GetString(), out var dto))
                    {
                        map[entry.Name.Trim()] = dto;
                    }
                }
            }
            return map;
        }

        public static Dictionary<string, DateTimeOffset> ReadCommissionedMapFromSettingsFile(string settingsFilePath)
        {
            try
            {
                if (!File.Exists(settingsFilePath))
                {
                    return new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
                }

                using var fs = new FileStream(settingsFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var doc = JsonDocument.Parse(fs);
                return ReadCommissionedMapFromSettingsElement(doc.RootElement);
            }
            catch
            {
                return new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
            }
        }

        public static bool IsTransientWarmupStatusCode(int statusCode)
            => statusCode is 500 or 502 or 503 or 504 or 404 or 429;

        public static async Task<DateTimeOffset?> TryProbeModelModifiedAtFromTagsAsync(
            HttpClient httpClient,
            string baseUrl,
            string modelName,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(modelName))
            {
                return null;
            }

            try
            {
                string normUrl = baseUrl.Trim().TrimEnd('/');
                if (!normUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !normUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    normUrl = "http://" + normUrl;
                }

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(3));

                using var resp = await httpClient.GetAsync($"{normUrl}/api/tags", cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;

                string json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("models", out var arr) || arr.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                DateTimeOffset? best = null;
                foreach (var item in arr.EnumerateArray())
                {
                    string? name = item.TryGetProperty("name", out var np) ? np.GetString() : null;
                    if (!ModelNamesMatch(name, modelName)) continue;

                    if (item.TryGetProperty("modified_at", out var mp) &&
                        mp.ValueKind == JsonValueKind.String &&
                        DateTimeOffset.TryParse(mp.GetString(), out var modUtc))
                    {
                        if (!best.HasValue || modUtc > best.Value)
                        {
                            best = modUtc;
                        }
                    }
                }
                return best;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Sends an Ollama inference request. If the target model was commissioned within the leniency
        /// window (default 5 minutes) and Ollama returns HTTP 500/502/503/504/404 or a transient connection
        /// error while spinning up the runner, invokes <paramref name="onWaitingStatus"/> with
        /// "Waiting for agent to come online..." and keeps the request queued until the model responds
        /// or the 5-minute leniency timeout expires.
        /// </summary>
        public static async Task<HttpResponseMessage> SendWithCommissioningLeniencyAsync(
            HttpClient httpClient,
            Func<HttpRequestMessage> requestFactory,
            string baseUrl,
            string modelName,
            IReadOnlyDictionary<string, DateTimeOffset>? commissionedTimestampsUtc,
            Action<string>? onWaitingStatus = null,
            TimeSpan? leniencyWindowOverride = null,
            TimeSpan? retryIntervalOverride = null,
            Func<DateTimeOffset>? utcNowProvider = null,
            CancellationToken ct = default)
        {
            var nowFn = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
            TimeSpan leniencyWindow = leniencyWindowOverride ?? DefaultLeniencyWindow;
            TimeSpan retryInterval = retryIntervalOverride ?? DefaultRetryInterval;

            DateTimeOffset requestStartUtc = nowFn();
            DateTimeOffset? commissionedUtc = LookupCommissionedTimestamp(modelName, commissionedTimestampsUtc);
            bool eligibleForLeniency = IsTimestampWithinLeniencyWindow(commissionedUtc, requestStartUtc, leniencyWindow);
            DateTimeOffset? deadlineUtc = eligibleForLeniency ? requestStartUtc + leniencyWindow : null;

            bool probedTagsFallback = false;
            bool notifiedWaiting = false;

            while (true)
            {
                ct.ThrowIfCancellationRequested();

                HttpResponseMessage? resp = null;
                try
                {
                    using var req = requestFactory();
                    resp = await httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

                    if (resp.IsSuccessStatusCode)
                    {
                        return resp;
                    }

                    int statusCode = (int)resp.StatusCode;
                    string reasonPhrase = string.IsNullOrWhiteSpace(resp.ReasonPhrase) ? "Server Error" : resp.ReasonPhrase;
                    string errorDetail = await TryReadOllamaErrorBodyAsync(resp, ct).ConfigureAwait(false);
                    resp.Dispose();
                    resp = null;

                    if (IsTransientWarmupStatusCode(statusCode))
                    {
                        if (!deadlineUtc.HasValue && !probedTagsFallback)
                        {
                            probedTagsFallback = true;
                            var tagModifiedUtc = await TryProbeModelModifiedAtFromTagsAsync(httpClient, baseUrl, modelName, ct).ConfigureAwait(false);
                            if (IsTimestampWithinLeniencyWindow(tagModifiedUtc, nowFn(), leniencyWindow))
                            {
                                deadlineUtc = requestStartUtc + leniencyWindow;
                            }
                        }

                        if (deadlineUtc.HasValue && nowFn() < deadlineUtc.Value)
                        {
                            if (!notifiedWaiting)
                            {
                                notifiedWaiting = true;
                                onWaitingStatus?.Invoke(WaitingForAgentMessage);
                            }
                            await Task.Delay(retryInterval, ct).ConfigureAwait(false);
                            continue;
                        }
                    }

                    string finalMsg = FormatHttpFailureMessage(statusCode, reasonPhrase, errorDetail, notifiedWaiting);
                    throw new HttpRequestException(finalMsg, null, (HttpStatusCode)statusCode);
                }
                catch (OperationCanceledException)
                {
                    resp?.Dispose();
                    throw;
                }
                catch (HttpRequestException ex) when (ex.StatusCode == null)
                {
                    resp?.Dispose();

                    if (deadlineUtc.HasValue && nowFn() < deadlineUtc.Value)
                    {
                        if (!notifiedWaiting)
                        {
                            notifiedWaiting = true;
                            onWaitingStatus?.Invoke(WaitingForAgentMessage);
                        }
                        await Task.Delay(retryInterval, ct).ConfigureAwait(false);
                        continue;
                    }
                    throw;
                }
            }
        }

        private static async Task<string> TryReadOllamaErrorBodyAsync(HttpResponseMessage resp, CancellationToken ct)
        {
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));
                string raw = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(raw)) return "";

                try
                {
                    using var doc = JsonDocument.Parse(raw);
                    if (doc.RootElement.TryGetProperty("error", out var errProp) && errProp.ValueKind == JsonValueKind.String)
                    {
                        return (errProp.GetString() ?? "").Trim();
                    }
                }
                catch
                {
                }

                string trimmed = raw.Trim();
                return trimmed.Length > 240 ? trimmed[..240] + "…" : trimmed;
            }
            catch
            {
                return "";
            }
        }

        private static string FormatHttpFailureMessage(int statusCode, string reasonPhrase, string ollamaDetail, bool waitedFullLeniencyWindow)
        {
            var sb = new StringBuilder();
            if (waitedFullLeniencyWindow)
            {
                sb.Append($"Agent did not finish coming online within 5 minutes (HTTP {statusCode} {reasonPhrase}).");
            }
            else
            {
                sb.Append($"HTTP {statusCode} ({reasonPhrase}).");
            }

            if (!string.IsNullOrWhiteSpace(ollamaDetail))
            {
                sb.Append(' ').Append(ollamaDetail);
            }
            return sb.ToString();
        }
    }
}
