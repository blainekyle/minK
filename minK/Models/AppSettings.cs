using System;

namespace mink.Models
{
    public class OllamaConfig
    {
        public string BaseUrl { get; set; } = "http://localhost:11434";
        public string ModelName { get; set; } = "qwen2.5-coder:7b";
        public double Temperature { get; set; } = 0.2;
        public int ContextWindow { get; set; } = 8192;

        public OllamaConfig Clone() => new OllamaConfig
        {
            BaseUrl = BaseUrl,
            ModelName = ModelName,
            Temperature = Temperature,
            ContextWindow = ContextWindow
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

        // Dialogs & Confirmations
        public bool ConfirmClearChat { get; set; } = true;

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
            ConfirmClearChat = ConfirmClearChat,
            CheckForUpdatesOnLaunch = CheckForUpdatesOnLaunch,
            PeriodicUpdateCheckEnabled = PeriodicUpdateCheckEnabled,
            PeriodicUpdateIntervalDays = PeriodicUpdateIntervalDays,
            LastUpdateCheckUtc = LastUpdateCheckUtc,
            NextScheduledUpdateCheckUtc = NextScheduledUpdateCheckUtc
        };
    }
}
