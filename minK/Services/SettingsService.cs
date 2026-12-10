using System;
using System.IO;
using System.Text;
using System.Text.Json;
using mink.Models;

namespace mink.Services
{
    public class SettingsService
    {
        private readonly string _settingsFilePath;
        private readonly object _ioLock = new();
        public DateTimeOffset LastLocalSaveUtc { get; private set; } = DateTimeOffset.MinValue;

        public static string DefaultSettingsFilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "minK",
            "settings.json");

        public SettingsService()
            : this(DefaultSettingsFilePath)
        {
        }

        public SettingsService(string settingsFilePath)
        {
            _settingsFilePath = settingsFilePath;
        }

        public string SettingsFilePath => _settingsFilePath;

        public AppSettings Load()
        {
            lock (_ioLock)
            {
                if (File.Exists(_settingsFilePath))
                {
                    try
                    {
                        using var fs = new FileStream(_settingsFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var sr = new StreamReader(fs, Encoding.UTF8);
                        string json = sr.ReadToEnd();
                        var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                        if (loaded != null)
                        {
                            loaded.Ollama ??= new OllamaConfig();
                            if (string.IsNullOrWhiteSpace(loaded.Ollama.KeepAlive))
                            {
                                loaded.Ollama.KeepAlive = "5m";
                            }
                            if (string.IsNullOrWhiteSpace(loaded.AgentPipelineMode))
                            {
                                loaded.AgentPipelineMode = "auto";
                            }
                            loaded.RecentFiles ??= new System.Collections.Generic.List<string>();
                            loaded.FileTypeUsageCounts = loaded.FileTypeUsageCounts != null
                                ? new System.Collections.Generic.Dictionary<string, int>(loaded.FileTypeUsageCounts, StringComparer.OrdinalIgnoreCase)
                                : new System.Collections.Generic.Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                            loaded.ModelCommissionedUtc = loaded.ModelCommissionedUtc != null
                                ? new System.Collections.Generic.Dictionary<string, DateTimeOffset>(loaded.ModelCommissionedUtc, StringComparer.OrdinalIgnoreCase)
                                : new System.Collections.Generic.Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
                            return loaded;
                        }
                    }
                    catch
                    {
                        // Fallback to default settings if deserialization fails
                    }
                }

                var settings = new AppSettings();
                Save(settings);
                return settings;
            }
        }

        public void Save(AppSettings settings)
        {
            lock (_ioLock)
            {
                string? dir = Path.GetDirectoryName(_settingsFilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                LastLocalSaveUtc = DateTimeOffset.UtcNow;
                string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
                string tmpPath = _settingsFilePath + ".tmp";
                File.WriteAllText(tmpPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tmpPath, _settingsFilePath, overwrite: true);
                LastLocalSaveUtc = DateTimeOffset.UtcNow;
            }
        }
    }
}
