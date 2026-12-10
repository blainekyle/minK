using Avalonia.Controls;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace mink.Chat
{
    public partial class ChatHostWindow : Window
    {
        private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(10) };
        private readonly string _appDataDir;
        private readonly string _settingsPath;
        private readonly string _sessionsPath;
        private FileSystemWatcher? _settingsWatcher;
        private CancellationTokenSource? _activeChatCts;

        private string _baseUrl = "http://localhost:11434";
        private string _activeModel = "qwen2.5-coder:7b";
        private double _temperature = 0.2;
        private int _contextWindow = 8192;
        private string _keepAlive = "5m";
        private Dictionary<string, DateTimeOffset> _commissionedModelsUtc = new(StringComparer.OrdinalIgnoreCase);

        public ChatHostWindow()
        {
            InitializeComponent();

            _appDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "minK");
            Directory.CreateDirectory(_appDataDir);
            _settingsPath = Path.Combine(_appDataDir, "settings.json");
            _sessionsPath = Path.Combine(_appDataDir, "chat-sessions.json");

            LoadSharedMinkSettings();
            StartWatchingSharedSettings();

            ChatSurface.WebMessageReceived += (_, raw) =>
                Dispatcher.UIThread.Post(() => _ = HandleWebMessageAsync(raw));

            Closed += (_, _) =>
            {
                _activeChatCts?.Cancel();
                _settingsWatcher?.Dispose();
            };
        }

        private void LoadSharedMinkSettings()
        {
            try
            {
                if (!File.Exists(_settingsPath)) return;
                using var fs = new FileStream(_settingsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var doc = JsonDocument.Parse(fs);
                if (doc.RootElement.TryGetProperty("Ollama", out var ollama) && ollama.ValueKind == JsonValueKind.Object)
                {
                    if (ollama.TryGetProperty("BaseUrl", out var b) && b.ValueKind == JsonValueKind.String)
                        _baseUrl = NormalizeUrl(b.GetString());
                    if (ollama.TryGetProperty("ModelName", out var m) && m.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(m.GetString()))
                        _activeModel = m.GetString()!.Trim();
                    if (ollama.TryGetProperty("Temperature", out var t) && t.TryGetDouble(out double tv))
                        _temperature = tv;
                    if (ollama.TryGetProperty("ContextWindow", out var c) && c.TryGetInt32(out int cv))
                        _contextWindow = cv;
                    if (ollama.TryGetProperty("KeepAlive", out var k) && k.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(k.GetString()))
                        _keepAlive = k.GetString()!.Trim();
                }

                _commissionedModelsUtc = mink.Services.ModelWarmupCoordinator.ReadCommissionedMapFromSettingsElement(doc.RootElement);
            }
            catch
            {
            }

            Dispatcher.UIThread.Post(() =>
            {
                TitleStatusLabel.Text = $"{_activeModel}  •  {_baseUrl.Replace("http://", "").Replace("https://", "")}";
            });
        }

        private void StartWatchingSharedSettings()
        {
            try
            {
                _settingsWatcher = new FileSystemWatcher(_appDataDir, "settings.json")
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                    EnableRaisingEvents = true
                };

                void ReloadHandler(object? s, FileSystemEventArgs e)
                {
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(300).ConfigureAwait(false);
                        LoadSharedMinkSettings();
                        var (online, models) = await ProbeModelsAsync().ConfigureAwait(false);
                        PostToUi(new
                        {
                            type = "modelsUpdated",
                            online,
                            models,
                            activeModel = _activeModel,
                            baseUrl = _baseUrl
                        });
                    });
                }

                _settingsWatcher.Changed += ReloadHandler;
                _settingsWatcher.Created += ReloadHandler;
                _settingsWatcher.Renamed += (s, e) => ReloadHandler(s, e);
            }
            catch
            {
            }
        }

        private async Task HandleWebMessageAsync(string rawJson)
        {
            try
            {
                using var doc = JsonDocument.Parse(rawJson);
                var root = doc.RootElement;
                string? type = root.TryGetProperty("type", out var tp) ? tp.GetString() : null;
                if (string.IsNullOrEmpty(type)) return;

                switch (type)
                {
                    case "ready":
                    {
                        LoadSharedMinkSettings();
                        var (online, models) = await ProbeModelsAsync();
                        string sessionsRaw = File.Exists(_sessionsPath)
                            ? await File.ReadAllTextAsync(_sessionsPath)
                            : "[]";
                        JsonElement sessionsElem;
                        try
                        {
                            using var sDoc = JsonDocument.Parse(sessionsRaw);
                            sessionsElem = sDoc.RootElement.Clone();
                        }
                        catch
                        {
                            using var emptyDoc = JsonDocument.Parse("[]");
                            sessionsElem = emptyDoc.RootElement.Clone();
                        }

                        PostToUi(new
                        {
                            type = "init",
                            baseUrl = _baseUrl,
                            activeModel = _activeModel,
                            temperature = _temperature,
                            contextWindow = _contextWindow,
                            keepAlive = _keepAlive,
                            online,
                            models,
                            sessions = sessionsElem,
                            hasCoat = FindExecutable("minKCoat.exe", "minK COAT") != null,
                            hasMink = FindExecutable("minK.exe", "minK") != null
                        });
                        break;
                    }

                    case "refreshModels":
                    {
                        LoadSharedMinkSettings();
                        var (online, models) = await ProbeModelsAsync();
                        PostToUi(new
                        {
                            type = "modelsUpdated",
                            online,
                            models,
                            activeModel = _activeModel,
                            baseUrl = _baseUrl
                        });
                        break;
                    }

                    case "selectModel":
                    {
                        string? chosen = root.TryGetProperty("model", out var mp) ? mp.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(chosen))
                        {
                            _activeModel = chosen.Trim();
                            TitleStatusLabel.Text = $"{_activeModel}  •  {_baseUrl.Replace("http://", "").Replace("https://", "")}";
                        }
                        break;
                    }

                    case "saveSessions":
                    {
                        if (root.TryGetProperty("sessions", out var sp))
                        {
                            string formatted = JsonSerializer.Serialize(sp, new JsonSerializerOptions { WriteIndented = true });
                            string tmp = _sessionsPath + ".tmp";
                            await File.WriteAllTextAsync(tmp, formatted, new UTF8Encoding(false));
                            File.Move(tmp, _sessionsPath, overwrite: true);
                        }
                        break;
                    }

                    case "streamChat":
                    {
                        string reqId = root.TryGetProperty("requestId", out var rp) ? (rp.GetString() ?? "1") : "1";
                        string model = root.TryGetProperty("model", out var mp) && !string.IsNullOrWhiteSpace(mp.GetString())
                            ? mp.GetString()!.Trim()
                            : _activeModel;
                        _activeModel = model;
                        TitleStatusLabel.Text = $"{_activeModel}  •  {_baseUrl.Replace("http://", "").Replace("https://", "")}";

                        var messagesPayload = new List<object>();
                        string? sysPrompt = root.TryGetProperty("systemPrompt", out var sysP) ? sysP.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(sysPrompt))
                        {
                            messagesPayload.Add(new { role = "system", content = sysPrompt });
                        }

                        if (root.TryGetProperty("messages", out var arr) && arr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var m in arr.EnumerateArray())
                            {
                                string role = m.TryGetProperty("role", out var r) ? (r.GetString() ?? "user") : "user";
                                string content = m.TryGetProperty("content", out var c) ? (c.GetString() ?? "") : "";
                                messagesPayload.Add(new { role, content });
                            }
                        }

                        _activeChatCts?.Cancel();
                        var cts = new CancellationTokenSource();
                        _activeChatCts = cts;
                        _ = Task.Run(() => StreamOllamaChatAsync(reqId, model, messagesPayload, cts.Token));
                        break;
                    }

                    case "stopChat":
                        _activeChatCts?.Cancel();
                        break;

                    case "unloadVram":
                    {
                        string model = root.TryGetProperty("model", out var mp) && !string.IsNullOrWhiteSpace(mp.GetString())
                            ? mp.GetString()!.Trim()
                            : _activeModel;
                        bool unloaded = await UnloadVramAsync(model);
                        PostToUi(new
                        {
                            type = "toast",
                            ok = unloaded,
                            message = unloaded
                                ? $"Freed GPU VRAM for {model}."
                                : $"Could not reach Ollama to unload {model}."
                        });
                        break;
                    }

                    case "openInMink":
                    {
                        string sessionId = root.TryGetProperty("sessionId", out var sidP) ? (sidP.GetString() ?? "default") : "default";
                        string messageKey = root.TryGetProperty("messageKey", out var mkP) ? (mkP.GetString() ?? "") : "";
                        int clickedIndex = root.TryGetProperty("clickedIndex", out var ciP) && ciP.TryGetInt32(out int ciVal) ? ciVal : 0;

                        var rawBlocks = new List<mink.Services.RawChatCodeBlock>();
                        if (root.TryGetProperty("blocks", out var bArr) && bArr.ValueKind == JsonValueKind.Array)
                        {
                            int fallbackIdx = 0;
                            foreach (var bElem in bArr.EnumerateArray())
                            {
                                int idx = bElem.TryGetProperty("index", out var ip) && ip.TryGetInt32(out int iv) ? iv : fallbackIdx;
                                string bLang = bElem.TryGetProperty("language", out var lp) ? (lp.GetString() ?? "txt") : "txt";
                                string bCode = bElem.TryGetProperty("code", out var cp) ? (cp.GetString() ?? "") : "";
                                string bCtx = bElem.TryGetProperty("precedingContext", out var ctxP) ? (ctxP.GetString() ?? "") : "";
                                rawBlocks.Add(new mink.Services.RawChatCodeBlock
                                {
                                    Index = idx,
                                    Language = bLang,
                                    Code = bCode,
                                    PrecedingContext = bCtx
                                });
                                fallbackIdx++;
                            }
                        }

                        if (rawBlocks.Count == 0)
                        {
                            string code = root.TryGetProperty("code", out var cp) ? (cp.GetString() ?? "") : "";
                            string lang = root.TryGetProperty("language", out var lp) ? (lp.GetString() ?? "txt") : "txt";
                            rawBlocks.Add(new mink.Services.RawChatCodeBlock
                            {
                                Index = 0,
                                Language = lang,
                                Code = code
                            });
                            clickedIndex = 0;
                        }

                        OpenSnippetsInMink(sessionId, messageKey, clickedIndex, rawBlocks);
                        break;
                    }

                    case "openCoat":
                    {
                        string? exe = FindExecutable("minKCoat.exe", "minK COAT");
                        if (!string.IsNullOrEmpty(exe))
                        {
                            Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });
                        }
                        else
                        {
                            PostToUi(new { type = "toast", ok = false, message = "minKCoat.exe not found." });
                        }
                        break;
                    }
                }
            }
            catch
            {
            }
        }

        private async Task StreamOllamaChatAsync(string requestId, string model, List<object> messages, CancellationToken ct)
        {
            try
            {
                var body = new
                {
                    model,
                    messages,
                    stream = true,
                    keep_alive = _keepAlive,
                    options = new
                    {
                        temperature = _temperature,
                        num_ctx = _contextWindow
                    }
                };

                string serializedBody = JsonSerializer.Serialize(body);
                string endpoint = $"{_baseUrl}/api/chat";

                // Read latest commissioning timestamps directly from settings.json so even brand-new COAT pulls are caught immediately
                var latestCommissioned = mink.Services.ModelWarmupCoordinator.ReadCommissionedMapFromSettingsFile(_settingsPath);
                foreach (var kvp in _commissionedModelsUtc)
                {
                    if (!latestCommissioned.TryGetValue(kvp.Key, out var existingTs) || kvp.Value > existingTs)
                    {
                        latestCommissioned[kvp.Key] = kvp.Value;
                    }
                }

                DateTimeOffset requestStartedUtc = DateTimeOffset.UtcNow;
                DateTimeOffset? commissionedAt = mink.Services.ModelWarmupCoordinator.LookupCommissionedTimestamp(model, latestCommissioned);
                DateTimeOffset? streamLeniencyDeadlineUtc =
                    mink.Services.ModelWarmupCoordinator.IsTimestampWithinLeniencyWindow(commissionedAt, requestStartedUtc)
                        ? requestStartedUtc + mink.Services.ModelWarmupCoordinator.DefaultLeniencyWindow
                        : null;

                bool emittedAnyTokens = false;

                while (true)
                {
                    ct.ThrowIfCancellationRequested();

                    using var resp = await mink.Services.ModelWarmupCoordinator.SendWithCommissioningLeniencyAsync(
                        _http,
                        () => new HttpRequestMessage(HttpMethod.Post, endpoint)
                        {
                            Content = new StringContent(serializedBody, Encoding.UTF8, "application/json")
                        },
                        _baseUrl,
                        model,
                        latestCommissioned,
                        onWaitingStatus: status => PostToUi(new { type = "chatStatus", requestId, status }),
                        ct: ct).ConfigureAwait(false);

                    using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(stream, Encoding.UTF8);

                    string? preTokenStreamError = null;

                    while (!ct.IsCancellationRequested)
                    {
                        string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                        if (line == null) break;
                        if (string.IsNullOrWhiteSpace(line)) continue;

                        using var doc = JsonDocument.Parse(line);
                        if (doc.RootElement.TryGetProperty("error", out var errProp) && errProp.ValueKind == JsonValueKind.String)
                        {
                            string streamErr = (errProp.GetString() ?? "Model runner error").Trim();
                            if (!emittedAnyTokens)
                            {
                                preTokenStreamError = streamErr;
                                break;
                            }
                            throw new InvalidOperationException(streamErr);
                        }

                        if (doc.RootElement.TryGetProperty("message", out var msgObj) &&
                            msgObj.TryGetProperty("content", out var contentProp))
                        {
                            string? delta = contentProp.GetString();
                            if (!string.IsNullOrEmpty(delta))
                            {
                                emittedAnyTokens = true;
                                PostToUi(new { type = "chatChunk", requestId, delta });
                            }
                        }
                    }

                    if (preTokenStreamError != null)
                    {
                        if (!streamLeniencyDeadlineUtc.HasValue)
                        {
                            var tagModUtc = await mink.Services.ModelWarmupCoordinator.TryProbeModelModifiedAtFromTagsAsync(
                                _http, _baseUrl, model, ct).ConfigureAwait(false);
                            if (mink.Services.ModelWarmupCoordinator.IsTimestampWithinLeniencyWindow(tagModUtc, DateTimeOffset.UtcNow))
                            {
                                streamLeniencyDeadlineUtc = requestStartedUtc + mink.Services.ModelWarmupCoordinator.DefaultLeniencyWindow;
                            }
                        }

                        if (streamLeniencyDeadlineUtc.HasValue && DateTimeOffset.UtcNow < streamLeniencyDeadlineUtc.Value)
                        {
                            PostToUi(new
                            {
                                type = "chatStatus",
                                requestId,
                                status = mink.Services.ModelWarmupCoordinator.WaitingForAgentMessage
                            });
                            await Task.Delay(mink.Services.ModelWarmupCoordinator.DefaultRetryInterval, ct).ConfigureAwait(false);
                            continue;
                        }

                        throw new InvalidOperationException(preTokenStreamError);
                    }

                    PostToUi(new { type = "chatDone", requestId, canceled = false });
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                PostToUi(new { type = "chatDone", requestId, canceled = true });
            }
            catch (Exception ex)
            {
                PostToUi(new { type = "chatError", requestId, error = ex.Message });
            }
        }

        private async Task<(bool Online, List<string> Models)> ProbeModelsAsync()
        {
            var list = new List<string>();
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3.5));
                using var resp = await _http.GetAsync($"{_baseUrl}/api/tags", cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return (false, list);

                string json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        if (item.TryGetProperty("name", out var n) && !string.IsNullOrWhiteSpace(n.GetString()))
                        {
                            list.Add(n.GetString()!);
                        }
                    }
                }
                return (true, list);
            }
            catch
            {
                return (false, list);
            }
        }

        private async Task<bool> UnloadVramAsync(string model)
        {
            try
            {
                string payload = JsonSerializer.Serialize(new { model, prompt = "", keep_alive = 0 });
                using var resp = await _http.PostAsync(
                    $"{_baseUrl}/api/generate",
                    new StringContent(payload, Encoding.UTF8, "application/json")).ConfigureAwait(false);
                return resp.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }

        private void OpenSnippetsInMink(
            string sessionId,
            string messageKey,
            int clickedIndex,
            IReadOnlyList<mink.Services.RawChatCodeBlock> blocks)
        {
            try
            {
                string filePath = mink.Services.ChatSnippetManifestService.StageMessageSnippets(
                    sessionId,
                    messageKey,
                    clickedIndex,
                    blocks);

                string toastText = blocks.Count > 1
                    ? $"Opened {Path.GetFileName(filePath)} in minK (linked {blocks.Count} chat snippets)."
                    : $"Opened {Path.GetFileName(filePath)} in minK.";

                string? minkExe = FindExecutable("minK.exe", "minK");
                if (!string.IsNullOrEmpty(minkExe))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = minkExe,
                        Arguments = $"\"{filePath}\"",
                        UseShellExecute = true
                    });
                    PostToUi(new { type = "toast", ok = true, message = toastText });
                }
                else
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "mink",
                        Arguments = $"\"{filePath}\"",
                        UseShellExecute = true
                    });
                }
            }
            catch (Exception ex)
            {
                PostToUi(new { type = "toast", ok = false, message = $"Could not launch minK: {ex.Message}" });
            }
        }

        private static string? FindExecutable(string exeName, string installDirName)
        {
            string baseDir = AppContext.BaseDirectory;
            string[] candidates =
            {
                Path.Combine(baseDir, exeName),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", installDirName, exeName),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), installDirName, exeName),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "minK", exeName),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "minK", exeName),
                Path.GetFullPath(Path.Combine(baseDir, "..", installDirName, exeName))
            };

            return candidates.FirstOrDefault(File.Exists);
        }

        private static string NormalizeUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "http://localhost:11434";
            string t = url.Trim().TrimEnd('/');
            if (!t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !t.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                t = "http://" + t;
            }
            return t;
        }

        private void PostToUi(object payload)
        {
            string json = JsonSerializer.Serialize(payload);
            ChatSurface.PostJsonMessage(json);
        }
    }
}
