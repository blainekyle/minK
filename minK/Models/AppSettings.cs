using System;
using System.Collections.Generic;

namespace mink.Models
{
    public class OllamaConfig
    {
        public string BaseUrl { get; set; } = "http://localhost:11434";
        public string ModelName { get; set; } = "qwen2.5-coder:7b";
        public double Temperature { get; set; } = 0.2;
        public int ContextWindow { get; set; } = 8192;
        public string KeepAlive { get; set; } = "5m";

        public OllamaConfig Clone() => new OllamaConfig
        {
            BaseUrl = BaseUrl,
            ModelName = ModelName,
            Temperature = Temperature,
            ContextWindow = ContextWindow,
            KeepAlive = KeepAlive
        };
    }

    public class AppSettings
    {
        public OllamaConfig Ollama { get; set; } = new OllamaConfig();

        // Editor Preferences
        public string Theme { get; set; } = "mink-dark";
        public int FontSize { get; set; } = 14;
        public int TabSize { get; set; } = 2;
        public bool WordWrap { get; set; } = true;
        public bool ShowMinimap { get; set; } = true;
        public bool AutoCloseTagsAndBrackets { get; set; } = true;

        // Workspace & Preview Preferences
        public bool DefaultLivePreview { get; set; } = true;
        public bool ShowPreviewOnStartup { get; set; } = true;
        public bool ShowAgentOnStartup { get; set; } = true;

        // Startup Document Preferences (configured when closing starter demo HTML or via Preferences)
        public bool HasConfiguredStartupDocument { get; set; } = false;
        public string StartupDocumentMode { get; set; } = "demo"; // "demo", "blank_html", "blank_type", "custom_file"
        public string StartupBlankTypeKey { get; set; } = "markdown";
        public string StartupCustomFilePath { get; set; } = "";

        // Scoped Team Agent & Thermal Management Preferences
        public string AgentPipelineMode { get; set; } = "auto"; // "auto", "single", "team"
        public bool ThermalGuardEnabled { get; set; } = false;
        public int ThermalPauseCelsius { get; set; } = 83;
        public int ThermalResumeCelsius { get; set; } = 72;
        public int InterTurnCooldownSeconds { get; set; } = 0;
        public bool PauseBetweenTurnsOnBattery { get; set; } = true;

        // Dialogs & Confirmations
        public bool ConfirmClearChat { get; set; } = true;

        // Recent Documents & Filetype Usage Frequency (for +New smart ordering)
        public List<string> RecentFiles { get; set; } = new();
        public Dictionary<string, int> FileTypeUsageCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        // Newly Commissioned Model Timestamps (5-minute startup leniency window before surfacing HTTP 500s)
        public Dictionary<string, DateTimeOffset> ModelCommissionedUtc { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        // Auto-Updater Preferences (Off by default to stay 100% offline unless opted in)
        public bool CheckForUpdatesOnLaunch { get; set; } = false;
        public bool PeriodicUpdateCheckEnabled { get; set; } = false;
        public int PeriodicUpdateIntervalDays { get; set; } = 30; // 30, 60, or 120
        public DateTimeOffset? LastUpdateCheckUtc { get; set; }
        public DateTimeOffset? NextScheduledUpdateCheckUtc { get; set; }

        public AppSettings Clone() => new AppSettings
        {
            Ollama = Ollama?.Clone() ?? new OllamaConfig(),
            Theme = Theme,
            FontSize = FontSize,
            TabSize = TabSize,
            WordWrap = WordWrap,
            ShowMinimap = ShowMinimap,
            AutoCloseTagsAndBrackets = AutoCloseTagsAndBrackets,
            DefaultLivePreview = DefaultLivePreview,
            ShowPreviewOnStartup = ShowPreviewOnStartup,
            ShowAgentOnStartup = ShowAgentOnStartup,
            HasConfiguredStartupDocument = HasConfiguredStartupDocument,
            StartupDocumentMode = StartupDocumentMode ?? "demo",
            StartupBlankTypeKey = StartupBlankTypeKey ?? "markdown",
            StartupCustomFilePath = StartupCustomFilePath ?? "",
            AgentPipelineMode = AgentPipelineMode,
            ThermalGuardEnabled = ThermalGuardEnabled,
            ThermalPauseCelsius = ThermalPauseCelsius,
            ThermalResumeCelsius = ThermalResumeCelsius,
            InterTurnCooldownSeconds = InterTurnCooldownSeconds,
            PauseBetweenTurnsOnBattery = PauseBetweenTurnsOnBattery,
            ConfirmClearChat = ConfirmClearChat,
            RecentFiles = RecentFiles != null ? new List<string>(RecentFiles) : new List<string>(),
            FileTypeUsageCounts = FileTypeUsageCounts != null
                ? new Dictionary<string, int>(FileTypeUsageCounts, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
            ModelCommissionedUtc = ModelCommissionedUtc != null
                ? new Dictionary<string, DateTimeOffset>(ModelCommissionedUtc, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase),
            CheckForUpdatesOnLaunch = CheckForUpdatesOnLaunch,
            PeriodicUpdateCheckEnabled = PeriodicUpdateCheckEnabled,
            PeriodicUpdateIntervalDays = PeriodicUpdateIntervalDays,
            LastUpdateCheckUtc = LastUpdateCheckUtc,
            NextScheduledUpdateCheckUtc = NextScheduledUpdateCheckUtc
        };
    }
}
