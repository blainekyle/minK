using mink.Models;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace mink.Services
{
    public sealed class UpdateReleaseInfo
    {
        public string TagName { get; init; } = "";
        public string Version { get; init; } = "";
        public string ReleaseTitle { get; init; } = "";
        public string ReleaseNotes { get; init; } = "";
        public string HtmlUrl { get; init; } = "https://github.com/blainekyle/minK/releases/latest";
        public string? InstallerDownloadUrl { get; init; }
        public string InstallerFileName { get; init; } = "";
        public long InstallerSizeBytes { get; init; }
        public string? Sha256SumsUrl { get; init; }
    }

    public sealed class UpdateCheckResult
    {
        public bool ReachedServer { get; init; }
        public bool IsUpdateAvailable { get; init; }
        public string CurrentVersion { get; init; } = UpdateService.CurrentVersion;
        public string? LatestVersion { get; init; }
        public UpdateReleaseInfo? Release { get; init; }
        public string? ErrorMessage { get; init; }
    }

    public readonly record struct UpdateDownloadProgress(long BytesReceived, long? TotalBytes)
    {
        public double Percentage => TotalBytes is > 0
            ? Math.Clamp((double)BytesReceived / TotalBytes.Value * 100.0, 0.0, 100.0)
            : 0.0;
    }

    /// <summary>
    /// Checks GitHub Releases for newer minK versions, manages periodic check timers (30/60/120 days),
    /// downloads and verifies the Windows installer payload, and launches it prior to graceful shutdown.
    /// </summary>
    public class UpdateService
    {
        public const string CurrentVersion = "1.2.0";
        public const string GitHubLatestApiUrl = "https://api.github.com/repos/blainekyle/minK/releases/latest";
        public const string GitHubLatestWebUrl = "https://github.com/blainekyle/minK/releases/latest";

        private readonly HttpClient _httpClient;

        public UpdateService(HttpClient? httpClient = null)
        {
            if (httpClient != null)
            {
                _httpClient = httpClient;
            }
            else
            {
                _httpClient = new HttpClient
                {
                    Timeout = TimeSpan.FromSeconds(15)
                };
                _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("minK", CurrentVersion));
                _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            }
        }

        public static int NormalizeIntervalDays(int days) => days switch
        {
            60 => 60,
            120 => 120,
            _ => 30
        };

        /// <summary>
        /// Determines whether an automatic startup update check is due at <paramref name="nowUtc"/>.
        /// Periodic mode checks on launch only when no timer exists yet or the 30/60/120-day timer has elapsed.
        /// </summary>
        public static bool IsStartupCheckDue(AppSettings settings, DateTimeOffset nowUtc)
        {
            if (settings == null) return false;

            if (settings.PeriodicUpdateCheckEnabled)
            {
                if (!settings.NextScheduledUpdateCheckUtc.HasValue)
                {
                    return true;
                }
                return nowUtc >= settings.NextScheduledUpdateCheckUtc.Value;
            }

            return settings.CheckForUpdatesOnLaunch;
        }

        /// <summary>
        /// Records a completed update check and advances the internal periodic timer by 30, 60, or 120 days.
        /// </summary>
        public static void RecordCompletedCheck(AppSettings settings, DateTimeOffset nowUtc)
        {
            if (settings == null) return;
            int intervalDays = NormalizeIntervalDays(settings.PeriodicUpdateIntervalDays);
            settings.LastUpdateCheckUtc = nowUtc;
            if (settings.PeriodicUpdateCheckEnabled)
            {
                settings.NextScheduledUpdateCheckUtc = nowUtc.AddDays(intervalDays);
            }
        }

        public static bool TryParseNormalizedVersion(string? rawTagOrVersion, out Version normalized, out bool isPrerelease)
        {
            normalized = new Version(0, 0, 0, 0);
            isPrerelease = false;

            if (string.IsNullOrWhiteSpace(rawTagOrVersion)) return false;

            string cleaned = rawTagOrVersion.Trim();
            if (cleaned.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned.Substring(1).Trim();
            }

            int dashIdx = cleaned.IndexOf('-');
            if (dashIdx >= 0)
            {
                isPrerelease = true;
                cleaned = cleaned.Substring(0, dashIdx);
            }

            int plusIdx = cleaned.IndexOf('+');
            if (plusIdx >= 0)
            {
                cleaned = cleaned.Substring(0, plusIdx);
            }

            string[] parts = cleaned.Split('.');
            if (parts.Length is < 2 or > 4) return false;

            int[] nums = new int[4];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i], out int val) || val < 0)
                {
                    return false;
                }
                nums[i] = val;
            }

            normalized = new Version(nums[0], nums[1], nums[2], nums[3]);
            return true;
        }

        public static bool IsVersionNewer(string? candidateTagOrVersion, string currentVersion = CurrentVersion)
        {
            if (!TryParseNormalizedVersion(candidateTagOrVersion, out var candidateVer, out bool candidatePre))
            {
                return false;
            }
            if (!TryParseNormalizedVersion(currentVersion, out var currentVer, out bool currentPre))
            {
                return false;
            }

            int cmp = candidateVer.CompareTo(currentVer);
            if (cmp != 0) return cmp > 0;

            // Same numeric tuple: a stable release is newer than a prerelease
            return currentPre && !candidatePre;
        }

        public async Task<UpdateCheckResult> CheckForUpdatesAsync(
            string currentVersion = CurrentVersion,
            CancellationToken ct = default)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, GitHubLatestApiUrl);
                using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

                if (resp.IsSuccessStatusCode)
                {
                    string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    return ParseGitHubReleaseJson(json, currentVersion);
                }

                // Fallback to GitHub web redirect (/releases/latest -> /releases/tag/vX.Y.Z) if API rate-limited
                if ((int)resp.StatusCode is 403 or 429)
                {
                    var fallback = await TryCheckViaWebRedirectAsync(currentVersion, ct).ConfigureAwait(false);
                    if (fallback != null) return fallback;
                }

                return new UpdateCheckResult
                {
                    ReachedServer = false,
                    IsUpdateAvailable = false,
                    CurrentVersion = currentVersion,
                    ErrorMessage = $"GitHub Releases returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase})."
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new UpdateCheckResult
                {
                    ReachedServer = false,
                    IsUpdateAvailable = false,
                    CurrentVersion = currentVersion,
                    ErrorMessage = ex.Message
                };
            }
        }

        public static UpdateCheckResult ParseGitHubReleaseJson(string json, string currentVersion = CurrentVersion)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tagName = root.TryGetProperty("tag_name", out var tagProp) ? (tagProp.GetString() ?? "") : "";
            string cleanVer = tagName.TrimStart('v', 'V').Trim();
            string title = root.TryGetProperty("name", out var nameProp) ? (nameProp.GetString() ?? tagName) : tagName;
            string notes = root.TryGetProperty("body", out var bodyProp) ? (bodyProp.GetString() ?? "") : "";
            string htmlUrl = root.TryGetProperty("html_url", out var urlProp) && !string.IsNullOrWhiteSpace(urlProp.GetString())
                ? urlProp.GetString()!
                : GitHubLatestWebUrl;

            string? installerUrl = null;
            string installerName = "";
            long installerSize = 0;
            string? sha256Url = null;

            if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsProp.EnumerateArray())
                {
                    string assetName = asset.TryGetProperty("name", out var an) ? (an.GetString() ?? "") : "";
                    string? downloadUrl = asset.TryGetProperty("browser_download_url", out var du) ? du.GetString() : null;
                    long size = asset.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long sVal) ? sVal : 0;

                    if (string.IsNullOrWhiteSpace(assetName) || string.IsNullOrWhiteSpace(downloadUrl))
                    {
                        continue;
                    }

                    if (string.Equals(assetName, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        sha256Url = downloadUrl;
                        continue;
                    }

                    if (assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        if (assetName.Contains("COAT", StringComparison.OrdinalIgnoreCase) ||
                            assetName.Contains("Foundry", StringComparison.OrdinalIgnoreCase) ||
                            assetName.Contains("Chat", StringComparison.OrdinalIgnoreCase) ||
                            assetName.Contains("Companion", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        bool isExactMainInstaller = assetName.StartsWith("minK-Setup-", StringComparison.OrdinalIgnoreCase);
                        bool isPreferredWinX64 = isExactMainInstaller ||
                                                 assetName.Contains("win-x64", StringComparison.OrdinalIgnoreCase);
                        if (installerUrl == null || isExactMainInstaller || (isPreferredWinX64 && !installerName.StartsWith("minK-Setup-", StringComparison.OrdinalIgnoreCase)))
                        {
                            installerUrl = downloadUrl;
                            installerName = assetName;
                            installerSize = size;
                        }
                    }
                }
            }

            // Deterministic asset URL fallback if release tag exists
            if (string.IsNullOrEmpty(installerUrl) && !string.IsNullOrEmpty(tagName) && !string.IsNullOrEmpty(cleanVer))
            {
                installerName = $"minK-Setup-{cleanVer}-win-x64.exe";
                installerUrl = $"https://github.com/blainekyle/minK/releases/download/{Uri.EscapeDataString(tagName)}/{Uri.EscapeDataString(installerName)}";
            }

            var releaseInfo = new UpdateReleaseInfo
            {
                TagName = tagName,
                Version = string.IsNullOrEmpty(cleanVer) ? tagName : cleanVer,
                ReleaseTitle = string.IsNullOrWhiteSpace(title) ? $"minK {tagName}" : title,
                ReleaseNotes = notes,
                HtmlUrl = htmlUrl,
                InstallerDownloadUrl = installerUrl,
                InstallerFileName = installerName,
                InstallerSizeBytes = installerSize,
                Sha256SumsUrl = sha256Url
            };

            bool newer = IsVersionNewer(tagName, currentVersion);
            return new UpdateCheckResult
            {
                ReachedServer = true,
                IsUpdateAvailable = newer,
                CurrentVersion = currentVersion,
                LatestVersion = releaseInfo.Version,
                Release = releaseInfo
            };
        }

        private async Task<UpdateCheckResult?> TryCheckViaWebRedirectAsync(string currentVersion, CancellationToken ct)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, GitHubLatestWebUrl);
                using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                string finalUri = resp.RequestMessage?.RequestUri?.ToString() ?? "";

                var m = Regex.Match(finalUri, @"/releases/tag/([^/?#]+)", RegexOptions.IgnoreCase);
                if (!m.Success) return null;

                string tagName = Uri.UnescapeDataString(m.Groups[1].Value);
                string cleanVer = tagName.TrimStart('v', 'V');
                string fileName = $"minK-Setup-{cleanVer}-win-x64.exe";
                string downloadUrl = $"https://github.com/blainekyle/minK/releases/download/{Uri.EscapeDataString(tagName)}/{Uri.EscapeDataString(fileName)}";
                string shaUrl = $"https://github.com/blainekyle/minK/releases/download/{Uri.EscapeDataString(tagName)}/SHA256SUMS.txt";

                var info = new UpdateReleaseInfo
                {
                    TagName = tagName,
                    Version = cleanVer,
                    ReleaseTitle = $"minK {tagName}",
                    ReleaseNotes = "",
                    HtmlUrl = finalUri,
                    InstallerDownloadUrl = downloadUrl,
                    InstallerFileName = fileName,
                    Sha256SumsUrl = shaUrl
                };

                return new UpdateCheckResult
                {
                    ReachedServer = true,
                    IsUpdateAvailable = IsVersionNewer(tagName, currentVersion),
                    CurrentVersion = currentVersion,
                    LatestVersion = cleanVer,
                    Release = info
                };
            }
            catch
            {
                return null;
            }
        }

        public async Task<string> DownloadInstallerAsync(
            UpdateReleaseInfo release,
            IProgress<UpdateDownloadProgress>? progress = null,
            CancellationToken ct = default)
        {
            if (release == null || string.IsNullOrWhiteSpace(release.InstallerDownloadUrl))
            {
                throw new InvalidOperationException("No Windows installer asset URL was found on this GitHub Release.");
            }

            string updatesDir = Path.Combine(Path.GetTempPath(), "minK-Updates");
            Directory.CreateDirectory(updatesDir);

            string safeFileName = string.IsNullOrWhiteSpace(release.InstallerFileName)
                ? $"minK-Setup-{release.Version}-win-x64.exe"
                : Path.GetFileName(release.InstallerFileName);

            string targetPath = Path.Combine(updatesDir, safeFileName);
            string partPath = targetPath + ".part";

            if (File.Exists(partPath))
            {
                try { File.Delete(partPath); } catch { }
            }

            // Use a dedicated longer-timeout stream request for ~35 MB binary downloads
            using var downloadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            downloadCts.CancelAfter(TimeSpan.FromMinutes(10));

            using var req = new HttpRequestMessage(HttpMethod.Get, release.InstallerDownloadUrl);
            using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, downloadCts.Token).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            long? totalBytes = resp.Content.Headers.ContentLength;
            if ((totalBytes == null || totalBytes <= 0) && release.InstallerSizeBytes > 0)
            {
                totalBytes = release.InstallerSizeBytes;
            }

            byte[] firstTwoBytes = new byte[2];
            int headerBytesSeen = 0;

            await using (var netStream = await resp.Content.ReadAsStreamAsync(downloadCts.Token).ConfigureAwait(false))
            await using (var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                byte[] buffer = new byte[65536];
                long received = 0;
                var sw = Stopwatch.StartNew();

                while (true)
                {
                    int read = await netStream.ReadAsync(buffer, downloadCts.Token).ConfigureAwait(false);
                    if (read <= 0) break;

                    for (int i = 0; i < read && headerBytesSeen < 2; i++)
                    {
                        firstTwoBytes[headerBytesSeen++] = buffer[i];
                    }

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), downloadCts.Token).ConfigureAwait(false);
                    received += read;

                    if (sw.ElapsedMilliseconds >= 40 || (totalBytes.HasValue && received >= totalBytes.Value))
                    {
                        sw.Restart();
                        progress?.Report(new UpdateDownloadProgress(received, totalBytes));
                    }
                }

                await fileStream.FlushAsync(downloadCts.Token).ConfigureAwait(false);
                progress?.Report(new UpdateDownloadProgress(received, totalBytes));
            }

            // Verify PE/MZ executable signature so captive-portal HTML pages are never executed
            if (headerBytesSeen < 2 || firstTwoBytes[0] != (byte)'M' || firstTwoBytes[1] != (byte)'Z')
            {
                try { File.Delete(partPath); } catch { }
                throw new InvalidDataException("Downloaded payload is not a valid Windows executable (MZ signature missing).");
            }

            // Optional SHA-256 verification when SHA256SUMS.txt is attached to the release
            if (!string.IsNullOrWhiteSpace(release.Sha256SumsUrl))
            {
                string? expectedSha256 = await TryFetchExpectedSha256Async(release.Sha256SumsUrl, safeFileName, ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(expectedSha256))
                {
                    string actualSha256 = await ComputeFileSha256HexAsync(partPath, ct).ConfigureAwait(false);
                    if (!string.Equals(expectedSha256, actualSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(partPath); } catch { }
                        throw new InvalidDataException($"Installer SHA-256 checksum mismatch (expected {expectedSha256[..12]}..., got {actualSha256[..12]}...).");
                    }
                }
            }

            File.Move(partPath, targetPath, overwrite: true);
            return targetPath;
        }

        public static string? ExtractSha256ForFile(string? sha256SumsContent, string fileName)
        {
            if (string.IsNullOrWhiteSpace(sha256SumsContent) || string.IsNullOrWhiteSpace(fileName))
            {
                return null;
            }

            string[] lines = sha256SumsContent.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                var m = Regex.Match(line, @"^([a-fA-F0-9]{64})\s+\*?(.+)$");
                if (m.Success)
                {
                    string hash = m.Groups[1].Value.ToLowerInvariant();
                    string candidateFile = Path.GetFileName(m.Groups[2].Value.Trim());
                    if (string.Equals(candidateFile, fileName, StringComparison.OrdinalIgnoreCase))
                    {
                        return hash;
                    }
                }
            }

            return null;
        }

        private async Task<string?> TryFetchExpectedSha256Async(string sha256Url, string installerFileName, CancellationToken ct)
        {
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
                using var resp = await _httpClient.GetAsync(sha256Url, timeoutCts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;
                string content = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                return ExtractSha256ForFile(content, installerFileName);
            }
            catch
            {
                return null;
            }
        }

        private static async Task<string> ComputeFileSha256HexAsync(string filePath, CancellationToken ct)
        {
            await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
            byte[] hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        public static void LaunchInstallerProcess(string installerPath)
        {
            if (string.IsNullOrWhiteSpace(installerPath) || !File.Exists(installerPath))
            {
                throw new FileNotFoundException("Downloaded installer file was not found.", installerPath);
            }

            var psi = new ProcessStartInfo
            {
                FileName = installerPath,
                UseShellExecute = true
            };

            var started = Process.Start(psi);
            if (started == null && OperatingSystem.IsWindows())
            {
                // Note: UseShellExecute can occasionally return null if handed off to an existing shell elevation broker,
                // while throwing Win32Exception if canceled or failed.
            }
        }
    }
}
