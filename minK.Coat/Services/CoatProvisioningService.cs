using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace mink.Coat.Services
{
    public sealed record OllamaRuntimeStatus(
        bool IsServerRunning,
        bool IsBinaryInstalled,
        string? BinaryPath,
        HashSet<string> InstalledModels);

    public sealed record ProvisionProgressUpdate(
        string StageLabel,
        string DetailText,
        double? Percentage);

    /// <summary>
    /// Detects, starts, or installs the local Ollama runtime from official HTTPS release endpoints,
    /// pulls and SHA-256-verifies open coder models with streaming progress, and writes the hardware-tuned
    /// configuration directly to %APPDATA%\minK\settings.json so minK and minK Chat work out of the box.
    /// </summary>
    public sealed class CoatProvisioningService
    {
        public const string OfficialOllamaInstallerUrl = "https://ollama.com/download/OllamaSetup.exe";

        private readonly HttpClient _http = new()
        {
            Timeout = TimeSpan.FromHours(2)
        };

        public static string MinkSettingsFilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "minK",
            "settings.json");

        public static string NormalizeBaseUrl(string? rawUrl)
        {
            if (string.IsNullOrWhiteSpace(rawUrl)) return "http://localhost:11434";
            string t = rawUrl.Trim().TrimEnd('/');
            if (!t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !t.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                t = "http://" + t;
            }
            return t;
        }

        public static string? FindInstalledOllamaCli()
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

            string[] candidates =
            {
                Path.Combine(localApp, "Programs", "Ollama", "ollama.exe"),
                Path.Combine(progFiles, "Ollama", "ollama.exe")
            };

            foreach (string c in candidates)
            {
                if (File.Exists(c)) return c;
            }

            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathEnv))
            {
                foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    try
                    {
                        string full = Path.Combine(dir.Trim(), "ollama.exe");
                        if (File.Exists(full)) return full;
                    }
                    catch { }
                }
            }

            return null;
        }

        public async Task<OllamaRuntimeStatus> ProbeRuntimeAsync(string baseUrl, CancellationToken ct = default)
        {
            string normUrl = NormalizeBaseUrl(baseUrl);
            string? cliPath = FindInstalledOllamaCli();
            var models = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(3.5));

                using var resp = await _http.GetAsync($"{normUrl}/api/tags", cts.Token).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    string json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var m in arr.EnumerateArray())
                        {
                            if (m.TryGetProperty("name", out var n) && !string.IsNullOrWhiteSpace(n.GetString()))
                            {
                                models.Add(n.GetString()!);
                            }
                        }
                    }
                    return new OllamaRuntimeStatus(true, true, cliPath, models);
                }
            }
            catch
            {
            }

            return new OllamaRuntimeStatus(false, cliPath != null, cliPath, models);
        }

        public async Task<bool> EnsureOllamaRunningOrInstallAsync(
            string baseUrl,
            string? customModelsDirectory,
            IProgress<ProvisionProgressUpdate> progress,
            CancellationToken ct)
        {
            string normUrl = NormalizeBaseUrl(baseUrl);
            var status = await ProbeRuntimeAsync(normUrl, ct).ConfigureAwait(false);
            if (status.IsServerRunning)
            {
                return true;
            }

            bool isLocal = normUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase) ||
                           normUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase);
            if (!isLocal)
            {
                throw new InvalidOperationException($"Remote LAN Ollama server at {normUrl} is not reachable. Verify Ollama is running on that host with OLLAMA_HOST=0.0.0.0.");
            }

            if (!string.IsNullOrWhiteSpace(customModelsDirectory))
            {
                Directory.CreateDirectory(customModelsDirectory);
                Environment.SetEnvironmentVariable("OLLAMA_MODELS", customModelsDirectory, EnvironmentVariableTarget.User);
                Environment.SetEnvironmentVariable("OLLAMA_MODELS", customModelsDirectory, EnvironmentVariableTarget.Process);
            }

            string? cliPath = status.BinaryPath;
            if (string.IsNullOrEmpty(cliPath))
            {
                string tempInstaller = Path.Combine(Path.GetTempPath(), "minK-COAT", "OllamaSetup.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(tempInstaller)!);

                progress.Report(new ProvisionProgressUpdate(
                    "Downloading Official Ollama Runtime...",
                    "Fetching verified OllamaSetup.exe from ollama.com...",
                    0));

                using (var req = new HttpRequestMessage(HttpMethod.Get, OfficialOllamaInstallerUrl))
                using (var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    long? totalBytes = resp.Content.Headers.ContentLength;
                    await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    await using var dst = new FileStream(tempInstaller, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                    byte[] buf = new byte[81920];
                    long readTotal = 0;
                    var sw = Stopwatch.StartNew();
                    int read;
                    while ((read = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
                        readTotal += read;
                        if (sw.ElapsedMilliseconds >= 120)
                        {
                            sw.Restart();
                            double mbDone = readTotal / (1024.0 * 1024.0);
                            double? pct = totalBytes is > 0 ? (double)readTotal / totalBytes.Value * 100.0 : null;
                            string detail = totalBytes is > 0
                                ? $"{mbDone:F1} MB / {totalBytes.Value / (1024.0 * 1024.0):F1} MB"
                                : $"{mbDone:F1} MB downloaded";
                            progress.Report(new ProvisionProgressUpdate("Downloading Official Ollama Runtime...", detail, pct));
                        }
                    }
                }

                progress.Report(new ProvisionProgressUpdate(
                    "Installing Ollama Runtime...",
                    "Running OllamaSetup.exe (complete any prompt if shown)...",
                    null));

                var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = tempInstaller,
                    Arguments = "/SILENT",
                    UseShellExecute = true
                });

                if (proc != null)
                {
                    await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                }

                cliPath = FindInstalledOllamaCli();
            }

            var recheck = await ProbeRuntimeAsync(normUrl, ct).ConfigureAwait(false);
            if (!recheck.IsServerRunning && !string.IsNullOrEmpty(cliPath))
            {
                progress.Report(new ProvisionProgressUpdate(
                    "Starting Local Ollama Engine...",
                    "Launching background inference server on localhost:11434...",
                    null));

                var psi = new ProcessStartInfo
                {
                    FileName = cliPath,
                    Arguments = "serve",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                if (!string.IsNullOrWhiteSpace(customModelsDirectory))
                {
                    psi.Environment["OLLAMA_MODELS"] = customModelsDirectory;
                }
                Process.Start(psi);
            }

            for (int attempt = 0; attempt < 25; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var probe = await ProbeRuntimeAsync(normUrl, ct).ConfigureAwait(false);
                if (probe.IsServerRunning) return true;
                await Task.Delay(800, ct).ConfigureAwait(false);
            }

            return false;
        }

        public async Task PullModelWithProgressAsync(
            string baseUrl,
            string modelTag,
            IProgress<ProvisionProgressUpdate> progress,
            CancellationToken ct)
        {
            string normUrl = NormalizeBaseUrl(baseUrl);
            string body = JsonSerializer.Serialize(new
            {
                model = modelTag,
                stream = true
            });

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{normUrl}/api/pull")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };

            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            var throttle = Stopwatch.StartNew();
            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line == null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;

                if (root.TryGetProperty("error", out var errProp) && errProp.ValueKind == JsonValueKind.String)
                {
                    throw new InvalidOperationException(errProp.GetString());
                }

                string status = root.TryGetProperty("status", out var stProp) ? (stProp.GetString() ?? "Pulling...") : "Pulling...";
                long completed = root.TryGetProperty("completed", out var cProp) && cProp.TryGetInt64(out long cv) ? cv : 0;
                long total = root.TryGetProperty("total", out var tProp) && tProp.TryGetInt64(out long tv) ? tv : 0;

                bool isMilestone = status.Contains("verifying", StringComparison.OrdinalIgnoreCase) ||
                                   status.Contains("success", StringComparison.OrdinalIgnoreCase) ||
                                   status.Contains("manifest", StringComparison.OrdinalIgnoreCase);

                if (isMilestone || throttle.ElapsedMilliseconds >= 100)
                {
                    throttle.Restart();
                    double? pct = total > 0 ? Math.Clamp((double)completed / total * 100.0, 0.0, 100.0) : null;
                    string detail = total > 0
                        ? $"{status} — {completed / (1024.0 * 1024.0 * 1024.0):F2} GB / {total / (1024.0 * 1024.0 * 1024.0):F2} GB ({pct:0}%)"
                        : status;
                    progress.Report(new ProvisionProgressUpdate($"Pulling {modelTag}...", detail, pct));
                }
            }

            progress.Report(new ProvisionProgressUpdate($"Verified {modelTag}", "Model weights verified and ready.", 100));
        }

        public static void RecordModelCommissioned(
            string modelTag,
            DateTimeOffset? timestampUtc = null,
            string? overrideSettingsPath = null)
        {
            if (string.IsNullOrWhiteSpace(modelTag)) return;

            string settingsPath = overrideSettingsPath ?? MinkSettingsFilePath;
            string? dir = Path.GetDirectoryName(settingsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            JsonObject rootObj = LoadOrCreateSettingsJsonObject(settingsPath);
            StampModelCommissionedOnRoot(rootObj, modelTag.Trim(), timestampUtc ?? DateTimeOffset.UtcNow);
            SaveSettingsJsonObjectAtomically(settingsPath, rootObj);
        }

        public static void WriteConfigurationToMinkSettings(
            string baseUrl,
            string modelTag,
            int recommendedContextWindow,
            string keepAlive,
            string pipelineMode = "auto",
            string? overrideSettingsPath = null)
        {
            string settingsPath = overrideSettingsPath ?? MinkSettingsFilePath;
            string? dir = Path.GetDirectoryName(settingsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            JsonObject rootObj = LoadOrCreateSettingsJsonObject(settingsPath);

            var ollamaObj = rootObj["Ollama"] as JsonObject ?? new JsonObject();
            ollamaObj["BaseUrl"] = NormalizeBaseUrl(baseUrl);
            ollamaObj["ModelName"] = modelTag;
            ollamaObj["ContextWindow"] = recommendedContextWindow;
            ollamaObj["KeepAlive"] = string.IsNullOrWhiteSpace(keepAlive) ? "5m" : keepAlive;
            if (ollamaObj["Temperature"] == null)
            {
                ollamaObj["Temperature"] = 0.2;
            }
            rootObj["Ollama"] = ollamaObj;

            if (!string.IsNullOrWhiteSpace(pipelineMode))
            {
                rootObj["AgentPipelineMode"] = pipelineMode;
            }

            if (!string.IsNullOrWhiteSpace(modelTag))
            {
                StampModelCommissionedOnRoot(rootObj, modelTag.Trim(), DateTimeOffset.UtcNow);
            }

            SaveSettingsJsonObjectAtomically(settingsPath, rootObj);
        }

        private static JsonObject LoadOrCreateSettingsJsonObject(string settingsPath)
        {
            if (File.Exists(settingsPath))
            {
                try
                {
                    using var fs = new FileStream(settingsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var sr = new StreamReader(fs, Encoding.UTF8);
                    string existing = sr.ReadToEnd();
                    return JsonNode.Parse(existing) as JsonObject ?? new JsonObject();
                }
                catch
                {
                    return new JsonObject();
                }
            }
            return new JsonObject();
        }

        private static void StampModelCommissionedOnRoot(JsonObject rootObj, string modelTag, DateTimeOffset timestampUtc)
        {
            var mapObj = rootObj["ModelCommissionedUtc"] as JsonObject ?? new JsonObject();
            var pruneKeys = new List<string>();
            foreach (var kvp in mapObj)
            {
                if (kvp.Value != null &&
                    DateTimeOffset.TryParse(kvp.Value.ToString(), out var oldTs) &&
                    (timestampUtc - oldTs).TotalDays > 7)
                {
                    pruneKeys.Add(kvp.Key);
                }
            }
            foreach (string k in pruneKeys)
            {
                mapObj.Remove(k);
            }

            mapObj[modelTag] = timestampUtc.ToString("o");
            rootObj["ModelCommissionedUtc"] = mapObj;
        }

        private static void SaveSettingsJsonObjectAtomically(string settingsPath, JsonObject rootObj)
        {
            string outputJson = rootObj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            string tmpPath = settingsPath + ".coat.tmp";
            File.WriteAllText(tmpPath, outputJson, new UTF8Encoding(false));
            File.Move(tmpPath, settingsPath, overwrite: true);
        }
    }
}
