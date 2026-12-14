using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using mink.Controls;
using mink.Models;
using mink.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace mink.ViewModels;

public class MainViewModel : ViewModelBase
{
    public const int MaxRecentFiles = 15;

    private readonly SettingsService _settingsService;
    private readonly OllamaClient _ollamaClient = new();
    private readonly DiffAndPatchService _diffService = new();
    private readonly DocumentStructureService _structureService = new();
    private readonly ThermalMonitorService _thermalMonitor = new();
    private readonly ScopedTeamAgentService _scopedTeamService;
    private readonly UpdateService _updateService = new();
    private FileSystemWatcher? _settingsWatcher;
    private FileSystemWatcher? _previewDirWatcher;
    private string? _watchedPreviewDir;
    private CancellationTokenSource? _settingsReloadDebounceCts;
    private CancellationTokenSource? _thermalPollCts;

    private AppSettings _settings;
    private ThermalSnapshot _latestThermalSnapshot = new(false, "None", null, null, null, false, null, null, null);
    private DocumentTab? _activeTab;
    private DocumentTab? _lastHtmlTab;

    private bool _isExplorerVisible;
    private bool _isPreviewVisible = true;
    private bool _userPreferredPreviewOpen = true;
    private bool _isPreviewDetached;
    private bool _isLivePreviewMode = true;
    private bool _isPreviewDarkMode;
    private bool _isChatVisible = true;

    private string _chatInput = "";
    private bool _isAgentEditMode = true;
    private bool _isGenerating;
    private bool _isTeamRunActive;
    private bool _isTeamPauseQueued;
    private TeamPipelineControlGate? _activeTeamGate;
    private ChatTurn? _activeStreamingTurn;
    private bool _isOllamaOnline;
    private string _openedFolderName = "NO FOLDER OPENED";
    private string? _openedFolderPath;

    private CancellationTokenSource? _generationCts;
    private CancellationTokenSource? _previewDebounceCts;
    private int _untitledCounter = 1;
    private long _saveRevision = 1;
    private long _previewRenderGeneration;

    public IWebSurface? EditorSurface { get; private set; }
    public IWebSurface? DockedPreviewSurface { get; private set; }
    public IWebSurface? DetachedPreviewSurface { get; private set; }

    // UI Dialog & Window Hooks
    public Func<Task<string[]?>>? PickOpenFilesDialog { get; set; }
    public Func<string, Task<string?>>? PickSaveFileDialog { get; set; }
    public Func<Task<string?>>? PickOpenFolderDialog { get; set; }
    public Func<AppSettings, OllamaClient, Task<AppSettings?>>? ShowSettingsDialog { get; set; }
    public Func<AppSettings, Task<AppSettings?>>? ShowPreferencesDialog { get; set; }
    public Func<UpdateReleaseInfo, bool, Task<bool>>? ShowUpdateDialog { get; set; }
    public Func<Task<(bool Confirmed, bool DontAskAgain)>>? ConfirmClearChatDialog { get; set; }
    public Func<bool, string, Task<Views.TabCloseUserDecision>>? ConfirmLastTabCloseAppDialog { get; set; }
    public Func<string, Task<Views.TabCloseUserDecision>>? ConfirmDirtyTabCloseDialog { get; set; }
    public Func<string, string?, Task<bool>>? ConfirmCreateMissingLinkedFileDialog { get; set; }
    public Func<AppSettings, Task<Views.StartupDocumentChoiceResult?>>? PromptStartupChoiceOnDemoCloseDialog { get; set; }
    public Func<IReadOnlyList<DuplicatedBase64AssetNotice>, string, Task<DuplicateBase64ResolutionMode>>? PromptDuplicateBase64ResolutionDialog { get; set; }
    public Func<string, string?, Task<string?>>? PickSaveAssetFileDialog { get; set; }
    public Action? RequestOpenDetachedPreviewWindow { get; set; }
    public Action? RequestCloseDetachedPreviewWindow { get; set; }
    public Action? RequestOpenTabSearchFlyout { get; set; }
    public Action? RequestGracefulShutdown { get; set; }
    public Action? ScrollChatToBottom { get; set; }

    public ObservableCollection<DocumentTab> Tabs { get; } = new();
    public ObservableCollection<RecentlyClosedTabRecord> RecentlyClosedTabs { get; } = new();
    public ObservableCollection<ChatTurn> ChatTurns { get; } = new();
    public ObservableCollection<ExplorerFileItem> FolderFiles { get; } = new();

    public AppSettings Settings => _settings;
    public OllamaClient OllamaClient => _ollamaClient;
    public UpdateService UpdateService => _updateService;
    public bool HasUnsavedTabs => Tabs.Any(t => t.IsDirty);

    public DocumentTab? ActiveTab
    {
        get => _activeTab;
        set
        {
            if (_activeTab != null)
            {
                _activeTab.PropertyChanged -= OnActiveTabPropertyChanged;
            }

            if (SetProperty(ref _activeTab, value))
            {
                if (_activeTab != null)
                {
                    _activeTab.PropertyChanged += OnActiveTabPropertyChanged;
                    if (_activeTab.Language == "html")
                    {
                        _lastHtmlTab = _activeTab;
                    }
                    _ = SyncActiveTabToMonacoAsync(_activeTab);
                }

                SyncPreviewVisibilityForActiveTab();
                NotifyActiveTabComputedProperties();
                _ = RefreshPreviewImmediateAsync();
            }
        }
    }

    public bool IsExplorerVisible
    {
        get => _isExplorerVisible;
        set => SetProperty(ref _isExplorerVisible, value);
    }

    public bool IsPreviewVisible
    {
        get => _isPreviewVisible;
        set
        {
            if (SetProperty(ref _isPreviewVisible, value))
            {
                OnPropertyChanged(nameof(IsDockedPreviewVisible));
                if (_isPreviewVisible)
                {
                    _ = RefreshPreviewImmediateAsync();
                }
            }
        }
    }

    public bool IsPreviewDetached
    {
        get => _isPreviewDetached;
        set
        {
            if (SetProperty(ref _isPreviewDetached, value))
            {
                OnPropertyChanged(nameof(IsDockedPreviewVisible));
                OnPropertyChanged(nameof(CanDetachPreview));
            }
        }
    }

    public bool IsDockedPreviewVisible => _isPreviewVisible && !_isPreviewDetached;
    public bool CanPreviewActiveWorkspace => GetPreviewTargetTab() != null;
    public bool CanDetachPreview => CanPreviewActiveWorkspace && !_isPreviewDetached;

    public bool IsPreviewDarkMode
    {
        get => _isPreviewDarkMode;
        set
        {
            if (SetProperty(ref _isPreviewDarkMode, value))
            {
                OnPropertyChanged(nameof(PreviewDarkModeButtonBg));
                OnPropertyChanged(nameof(PreviewDarkModeButtonFg));
                OnPropertyChanged(nameof(PreviewCanvasBackground));
                DockedPreviewSurface?.SetDefaultBackgroundColor(_isPreviewDarkMode);
                DetachedPreviewSurface?.SetDefaultBackgroundColor(_isPreviewDarkMode);
                _ = RefreshPreviewImmediateAsync();
            }
        }
    }

    public IBrush PreviewDarkModeButtonBg => _isPreviewDarkMode
        ? SolidColorBrush.Parse("#0E639C")
        : Brushes.Transparent;

    public IBrush PreviewDarkModeButtonFg => _isPreviewDarkMode
        ? Brushes.White
        : SolidColorBrush.Parse("#CCCCCC");

    public IBrush PreviewCanvasBackground => _isPreviewDarkMode
        ? SolidColorBrush.Parse("#1E1E1E")
        : Brushes.White;

    public bool IsLivePreviewMode
    {
        get => _isLivePreviewMode;
        set
        {
            if (SetProperty(ref _isLivePreviewMode, value))
            {
                OnPropertyChanged(nameof(LiveModeButtonBg));
                OnPropertyChanged(nameof(SavedModeButtonBg));
                OnPropertyChanged(nameof(PreviewModeStatusText));
                _ = RefreshPreviewImmediateAsync();
            }
        }
    }

    public IBrush LiveModeButtonBg => _isLivePreviewMode
        ? SolidColorBrush.Parse("#0E639C")
        : Brushes.Transparent;

    public IBrush SavedModeButtonBg => !_isLivePreviewMode
        ? SolidColorBrush.Parse("#0E639C")
        : Brushes.Transparent;

    public string PreviewModeStatusText => _isLivePreviewMode
        ? "Preview: Live Edits"
        : "Preview: Last Saved State";

    public bool IsChatVisible
    {
        get => _isChatVisible;
        set
        {
            if (SetProperty(ref _isChatVisible, value))
            {
                OnPropertyChanged(nameof(AgentSidebarIconFill));
            }
        }
    }

    public IBrush AgentSidebarIconFill => _isChatVisible
        ? SolidColorBrush.Parse("#CCCCCC")
        : Brushes.Transparent;

    public string ChatInput
    {
        get => _chatInput;
        set => SetProperty(ref _chatInput, value);
    }

    public bool IsAgentEditMode
    {
        get => _isAgentEditMode;
        set
        {
            if (SetProperty(ref _isAgentEditMode, value))
            {
                OnPropertyChanged(nameof(AgentModePillBg));
                OnPropertyChanged(nameof(AgentModeLabel));
            }
        }
    }

    public IBrush AgentModePillBg => _isAgentEditMode
        ? SolidColorBrush.Parse("#1F472A")
        : SolidColorBrush.Parse("#2D2D30");

    public string AgentModeLabel => _isAgentEditMode
        ? "✎ Agent Edits: ON"
        : "💬 Ask Only";

    public string AgentPipelineMode => _settings.AgentPipelineMode;

    public string AgentPipelineModeLabel => (_settings.AgentPipelineMode ?? "auto").ToLowerInvariant() switch
    {
        "single" => "⚡ Single Pass",
        "team" => "🧩 Scoped Team",
        _ => "✨ Auto Scope"
    };

    public string AgentPipelineModeTooltip => (_settings.AgentPipelineMode ?? "auto").ToLowerInvariant() switch
    {
        "single" => "Single-Pass Mode: Sends full document in one prompt (click to switch to Scoped Team)",
        "team" => "Scoped Team Mode: Procedural census + Orchestrator + sequential chunk workers (click to switch to Auto)",
        _ => "Auto Scope Mode: Uses Scoped Team Pipeline automatically for small (<7B) models or large files (click to switch)"
    };

    public IBrush AgentPipelineModePillBg => (_settings.AgentPipelineMode ?? "auto").ToLowerInvariant() switch
    {
        "team" => SolidColorBrush.Parse("#2B213A"),
        "single" => SolidColorBrush.Parse("#252528"),
        _ => SolidColorBrush.Parse("#19324A")
    };

    public bool IsTeamRunActive
    {
        get => _isTeamRunActive;
        set
        {
            if (SetProperty(ref _isTeamRunActive, value))
            {
                OnPropertyChanged(nameof(ChatPromptWatermark));
                OnPropertyChanged(nameof(TeamPauseButtonText));
            }
        }
    }

    public bool IsTeamPauseQueued
    {
        get => _isTeamPauseQueued;
        set
        {
            if (SetProperty(ref _isTeamPauseQueued, value))
            {
                OnPropertyChanged(nameof(TeamPauseButtonText));
            }
        }
    }

    public string TeamPauseButtonText => _isTeamPauseQueued ? "▶ Resume" : "⏸ Pause Next";

    public string ChatPromptWatermark => _isTeamRunActive
        ? "Team working — type a question or steering note for the Orchestrator and press Enter..."
        : "Ask your local model to edit active file... (Enter to send, Shift+Enter for newline)";

    public bool IsGenerating
    {
        get => _isGenerating;
        set
        {
            if (SetProperty(ref _isGenerating, value))
            {
                OnPropertyChanged(nameof(IsNotGenerating));
            }
        }
    }

    public bool IsNotGenerating => !_isGenerating;

    public bool IsOllamaOnline
    {
        get => _isOllamaOnline;
        set
        {
            if (SetProperty(ref _isOllamaOnline, value))
            {
                OnPropertyChanged(nameof(OllamaDotBrush));
                OnPropertyChanged(nameof(OllamaStatusBarText));
            }
        }
    }

    public IBrush OllamaDotBrush => _isOllamaOnline
        ? SolidColorBrush.Parse("#3FB950")
        : SolidColorBrush.Parse("#F85149");

    public string OllamaHeaderSummary => $"{_settings.Ollama.ModelName}";
    public string OllamaEndpointShort => _settings.Ollama.BaseUrl.Replace("http://", "").Replace("https://", "");

    public string OllamaStatusBarText => _isOllamaOnline
        ? $"● Ollama: {_settings.Ollama.ModelName} ({OllamaEndpointShort})"
        : $"○ Ollama Offline ({OllamaEndpointShort}) — Click to Configure";

    public string OpenedFolderName
    {
        get => _openedFolderName;
        set => SetProperty(ref _openedFolderName, value);
    }

    public string WindowTitle => _activeTab != null
        ? $"{_activeTab.DisplayTitle} — minK"
        : "minK";

    public string CursorStatusText => _activeTab != null
        ? $"Ln {_activeTab.CursorLine}, Col {_activeTab.CursorColumn}"
        : "Ln 1, Col 1";

    public string ActiveLanguageDisplay => _activeTab?.LanguageDisplay ?? "HTML";
    public bool ActiveTabHasPendingDiffs => _activeTab?.HasPendingDiffs ?? false;
    public bool ActiveTabCanRestoreTurn => GetLatestEditTurnForTab(_activeTab)?.CanRestoreTurn ?? false;
    public string ActiveTabDiffBannerText => _activeTab != null && _activeTab.PendingHunkCount > 0
        ? $"✦ Qwen marked {_activeTab.PendingHunkCount} edit(s) — Hover any highlighted green/red line for individual edit controls"
        : "";

    public string PreviewTargetTitle => GetPreviewTargetTab()?.Title ?? "No Preview Target";
    public string ChatTargetLabel => _activeTab != null ? $"Active: {_activeTab.Title}" : "No active file";

    public bool ActiveTabHasBase64 => (_activeTab?.Base64BlobCount ?? 0) > 0;
    public bool ActiveTabAllBase64Collapsed =>
        ActiveTabHasBase64 && (_activeTab!.Base64CollapsedCount >= _activeTab.Base64BlobCount);

    private string ActiveCollapsibleKindLabel
    {
        get
        {
            if (_activeTab == null || _activeTab.Base64BlobCount <= 0) return "Base64";
            int total = _activeTab.Base64BlobCount;
            int svg = Math.Clamp(_activeTab.CollapsibleSvgCount, 0, total);
            if (svg <= 0) return "Base64";
            if (svg >= total) return "SVG";
            return "B64/SVG";
        }
    }

    public string Base64ToggleButtonText => !ActiveTabHasBase64
        ? ""
        : ActiveTabAllBase64Collapsed
            ? $"▾ Expand {ActiveCollapsibleKindLabel} ({_activeTab!.Base64BlobCount})"
            : $"▸ Collapse {ActiveCollapsibleKindLabel} ({_activeTab!.Base64BlobCount})";

    public string Base64ToggleTooltipText
    {
        get
        {
            if (!ActiveTabHasBase64 || _activeTab == null) return "";
            string kind = ActiveCollapsibleKindLabel;
            if (ActiveTabAllBase64Collapsed)
            {
                return kind switch
                {
                    "SVG" => "Expand all collapsed inline SVGs (>256 chars) in active document",
                    "B64/SVG" => "Expand all collapsed inline Base64 and SVG (>256 chars) embeds in active document",
                    _ => "Expand all inline base64 data embeds in active document"
                };
            }
            return kind switch
            {
                "SVG" => "Collapse all inline SVGs (>256 chars) in active document",
                "B64/SVG" => "Collapse all inline Base64 and SVG (>256 chars) embeds in active document",
                _ => "Collapse all inline base64 data embeds after declaration + first 4 payload chars"
            };
        }
    }

    // Live GPU Hotspot & Color-Coded Rectangular Border Thermal Indicator Properties
    public ThermalSnapshot LatestThermalSnapshot => _latestThermalSnapshot;

    public ThermalHeatLevel CurrentThermalHeatLevel =>
        ThermalMonitorService.ClassifyHeatLevel(
            _latestThermalSnapshot.PreferredGpuTempCelsius,
            _settings.ThermalPauseCelsius);

    public bool HasGpuTempReading => _latestThermalSnapshot.PreferredGpuTempCelsius.HasValue;

    public string GpuTempBadgeText => _latestThermalSnapshot.PreferredGpuTempCelsius.HasValue
        ? $"{Math.Round(_latestThermalSnapshot.PreferredGpuTempCelsius.Value):0}°C"
        : "";

    public IBrush GpuTempTextBrush => CurrentThermalHeatLevel switch
    {
        ThermalHeatLevel.Hot => SolidColorBrush.Parse("#FCA5A5"),
        ThermalHeatLevel.Warm => SolidColorBrush.Parse("#FDE047"),
        _ => SolidColorBrush.Parse("#D6DEE8")
    };

    public IBrush ThermalBadgeBackgroundBrush => CurrentThermalHeatLevel switch
    {
        ThermalHeatLevel.Hot => SolidColorBrush.Parse("#341719"),
        ThermalHeatLevel.Warm => SolidColorBrush.Parse("#302713"),
        _ => SolidColorBrush.Parse("#222428")
    };

    public IBrush ThermalBadgeBorderBrush => CurrentThermalHeatLevel switch
    {
        ThermalHeatLevel.Hot => SolidColorBrush.Parse("#EF4444"),
        ThermalHeatLevel.Warm => SolidColorBrush.Parse("#FACC15"),
        _ => HasGpuTempReading
            ? SolidColorBrush.Parse("#8E96A4")
            : SolidColorBrush.Parse("#585E6A")
    };

    public string ThermalIndicatorTooltip
    {
        get
        {
            if (!_latestThermalSnapshot.HasTemperatureSensor || !_latestThermalSnapshot.PreferredGpuTempCelsius.HasValue)
            {
                string hint = _latestThermalSnapshot.DiagnosticHint ?? "Open MSI Afterburner or enable HWiNFO Shared Memory for GPU Hotspot readings";
                return $"GPU Thermal Monitor (Idle / Cool)\n{hint}\nClick to configure Thermal Guard in Preferences.";
            }

            string stateLabel = CurrentThermalHeatLevel switch
            {
                ThermalHeatLevel.Hot => "Hot",
                ThermalHeatLevel.Warm => "Warm",
                _ => "Cool"
            };

            string guardNote = _settings.ThermalGuardEnabled
                ? $"Thermal Guard: ON (Pause > {_settings.ThermalPauseCelsius}°C, Cool to {_settings.ThermalResumeCelsius}°C)"
                : $"Thermal Guard: Optional (Hot threshold {_settings.ThermalPauseCelsius}°C — click to configure)";

            return $"{_latestThermalSnapshot.FormatSummary()}  [{stateLabel}]\n{guardNote}";
        }
    }

    public bool HasRecentFiles => GetRecentFileEntries().Count > 0;

    // Commands
    public IRelayCommand NewFileCommand { get; }
    public IRelayCommand<string?> CreateNewTabOfTypeCommand { get; }
    public IRelayCommand<string?> OpenRecentFileCommand { get; }
    public IRelayCommand ClearRecentFilesCommand { get; }
    public IRelayCommand ReopenLastClosedTabCommand { get; }
    public IAsyncRelayCommand OpenFileCommand { get; }
    public IAsyncRelayCommand OpenFolderCommand { get; }
    public IAsyncRelayCommand SaveFileCommand { get; }
    public IAsyncRelayCommand SaveFileAsCommand { get; }
    public IRelayCommand<DocumentTab?> CloseTabCommand { get; }
    public IRelayCommand<DocumentTab?> SelectTabCommand { get; }
    public IRelayCommand<ExplorerFileItem?> OpenExplorerFileCommand { get; }
    public IRelayCommand FormatDocumentCommand { get; }
    public IRelayCommand ToggleAllBase64Command { get; }
    public IRelayCommand ToggleExplorerCommand { get; }
    public IRelayCommand TogglePreviewPaneCommand { get; }
    public IRelayCommand ToggleChatPaneCommand { get; }
    public IRelayCommand SetLivePreviewModeCommand { get; }
    public IRelayCommand SetSavedPreviewModeCommand { get; }
    public IRelayCommand TogglePreviewDarkModeCommand { get; }
    public IAsyncRelayCommand RefreshPreviewCommand { get; }
    public IRelayCommand DetachPreviewCommand { get; }
    public IRelayCommand ToggleAgentEditModeCommand { get; }
    public IRelayCommand CycleAgentPipelineModeCommand { get; }
    public IRelayCommand ToggleTeamPauseCommand { get; }
    public IRelayCommand InjectTeamNoteCommand { get; }
    public IRelayCommand BypassThermalWaitCommand { get; }
    public IAsyncRelayCommand SendPromptCommand { get; }
    public IRelayCommand StopGenerationCommand { get; }
    public IAsyncRelayCommand ClearChatCommand { get; }
    public IAsyncRelayCommand OpenSettingsCommand { get; }
    public IAsyncRelayCommand OpenPreferencesCommand { get; }
    public IRelayCommand<ChatTurn?> AcceptTurnCommand { get; }
    public IRelayCommand<ChatTurn?> CancelTurnCommand { get; }
    public IRelayCommand<ChatTurn?> RestoreTurnCommand { get; }
    public IRelayCommand AcceptActiveTabTurnCommand { get; }
    public IRelayCommand CancelActiveTabTurnCommand { get; }
    public IRelayCommand RestoreActiveTabTurnCommand { get; }
    public IRelayCommand<string?> SetActiveLanguageCommand { get; }

    public MainViewModel(SettingsService? settingsService = null)
    {
        _settingsService = settingsService ?? new SettingsService();
        _ollamaClient.CommissionedModelsProvider = () =>
            ModelWarmupCoordinator.ReadCommissionedMapFromSettingsFile(_settingsService.SettingsFilePath);
        _scopedTeamService = new ScopedTeamAgentService(_ollamaClient, _structureService, _diffService, _thermalMonitor);
        _settings = _settingsService.Load();
        _isLivePreviewMode = _settings.DefaultLivePreview;
        _userPreferredPreviewOpen = _settings.ShowPreviewOnStartup;
        _isPreviewVisible = _settings.ShowPreviewOnStartup;
        _isChatVisible = _settings.ShowAgentOnStartup;

        NewFileCommand = new RelayCommand(CreateNewUntitledTab);
        CreateNewTabOfTypeCommand = new RelayCommand<string?>(CreateNewUntitledTabForType);
        OpenRecentFileCommand = new RelayCommand<string?>(OpenRecentFile);
        ClearRecentFilesCommand = new RelayCommand(ClearRecentFiles);
        ReopenLastClosedTabCommand = new RelayCommand(ReopenLastClosedTab);
        OpenFileCommand = new AsyncRelayCommand(OpenFilesInteractiveAsync);
        OpenFolderCommand = new AsyncRelayCommand(OpenFolderInteractiveAsync);
        SaveFileCommand = new AsyncRelayCommand(SaveActiveFileAsync);
        SaveFileAsCommand = new AsyncRelayCommand(SaveActiveFileAsAsync);
        CloseTabCommand = new RelayCommand<DocumentTab?>(CloseTab);
        SelectTabCommand = new RelayCommand<DocumentTab?>(tab => { if (tab != null) ActiveTab = tab; });
        OpenExplorerFileCommand = new RelayCommand<ExplorerFileItem?>(item => { if (item != null) OpenFileReplacingWelcomeIfUntouched(item.FullPath); });
        FormatDocumentCommand = new RelayCommand(() => _ = SendToEditorAsync(new { type = "formatDocument" }));
        ToggleAllBase64Command = new RelayCommand(ToggleAllBase64InActiveTab);
        ToggleExplorerCommand = new RelayCommand(() => IsExplorerVisible = !IsExplorerVisible);
        TogglePreviewPaneCommand = new RelayCommand(TogglePreviewPane);
        ToggleChatPaneCommand = new RelayCommand(() => IsChatVisible = !IsChatVisible);
        SetLivePreviewModeCommand = new RelayCommand(() => IsLivePreviewMode = true);
        SetSavedPreviewModeCommand = new RelayCommand(() => IsLivePreviewMode = false);
        TogglePreviewDarkModeCommand = new RelayCommand(() => IsPreviewDarkMode = !IsPreviewDarkMode);
        RefreshPreviewCommand = new AsyncRelayCommand(RefreshPreviewImmediateAsync);
        DetachPreviewCommand = new RelayCommand(DetachPreviewToWindow);
        ToggleAgentEditModeCommand = new RelayCommand(() => IsAgentEditMode = !IsAgentEditMode);
        CycleAgentPipelineModeCommand = new RelayCommand(CycleAgentPipelineMode);
        ToggleTeamPauseCommand = new RelayCommand(ToggleTeamPauseBetweenTurns);
        InjectTeamNoteCommand = new RelayCommand(InjectNoteIntoActiveTeamRun);
        BypassThermalWaitCommand = new RelayCommand(() => _activeTeamGate?.BypassThermalHoldOnce());
        SendPromptCommand = new AsyncRelayCommand(SendPromptAsync);
        StopGenerationCommand = new RelayCommand(() => _generationCts?.Cancel());
        ClearChatCommand = new AsyncRelayCommand(ClearChatInteractiveAsync);
        OpenSettingsCommand = new AsyncRelayCommand(OpenSettingsAsync);
        OpenPreferencesCommand = new AsyncRelayCommand(OpenPreferencesAsync);
        AcceptTurnCommand = new RelayCommand<ChatTurn?>(AcceptTurn);
        CancelTurnCommand = new RelayCommand<ChatTurn?>(CancelTurn);
        RestoreTurnCommand = new RelayCommand<ChatTurn?>(RestoreTurn);
        AcceptActiveTabTurnCommand = new RelayCommand(AcceptActiveTabTurn);
        CancelActiveTabTurnCommand = new RelayCommand(CancelActiveTabTurn);
        RestoreActiveTabTurnCommand = new RelayCommand(RestoreActiveTabTurn);
        SetActiveLanguageCommand = new RelayCommand<string?>(SetActiveLanguage);

        CreateStarterWelcomeTab();
        StartSettingsHotReloadWatcher();
        _ = CheckOllamaStatusAsync();
    }

    public void AttachEditorSurface(IWebSurface surface)
    {
        EditorSurface = surface;
        EditorSurface.WebMessageReceived += (_, msg) =>
            Dispatcher.UIThread.Post(() => HandleEditorWebMessage(msg));

        string monacoRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot", "monaco");
        EditorSurface.MapLocalFolder("mink.editor", monacoRoot);
        _ = EditorSurface.NavigateAsync($"https://mink.editor/index.html?v={UpdateService.CurrentVersion}");
    }

    public void AttachDockedPreviewSurface(IWebSurface surface)
    {
        DockedPreviewSurface = surface;
        DockedPreviewSurface.SetDefaultBackgroundColor(_isPreviewDarkMode);
        DockedPreviewSurface.SurfaceReady += (_, _) =>
            Dispatcher.UIThread.Post(() =>
            {
                DockedPreviewSurface.SetDefaultBackgroundColor(_isPreviewDarkMode);
                _ = RefreshPreviewImmediateAsync();
            });
        DockedPreviewSurface.WebMessageReceived += (_, msg) =>
            Dispatcher.UIThread.Post(() => HandlePreviewWebMessage(msg));
    }

    public void AttachDetachedPreviewSurface(IWebSurface? surface)
    {
        DetachedPreviewSurface = surface;
        if (DetachedPreviewSurface != null)
        {
            DetachedPreviewSurface.SetDefaultBackgroundColor(_isPreviewDarkMode);
            DetachedPreviewSurface.SurfaceReady += (_, _) =>
                Dispatcher.UIThread.Post(() =>
                {
                    DetachedPreviewSurface.SetDefaultBackgroundColor(_isPreviewDarkMode);
                    _ = RefreshPreviewImmediateAsync();
                });
            DetachedPreviewSurface.WebMessageReceived += (_, msg) =>
                Dispatcher.UIThread.Post(() => HandlePreviewWebMessage(msg));
        }
    }

    public void OnDetachedWindowClosed(bool dockBackToMain)
    {
        DetachedPreviewSurface = null;
        IsPreviewDetached = false;
        _userPreferredPreviewOpen = dockBackToMain;
        IsPreviewVisible = dockBackToMain && CanPreviewActiveWorkspace;
        if (IsPreviewVisible)
        {
            _ = RefreshPreviewImmediateAsync();
        }
    }

    private void TogglePreviewPane()
    {
        if (IsPreviewDetached)
        {
            _userPreferredPreviewOpen = false;
            RequestCloseDetachedPreviewWindow?.Invoke();
            return;
        }
        if (!CanPreviewActiveWorkspace) return;
        _userPreferredPreviewOpen = !IsPreviewVisible;
        IsPreviewVisible = _userPreferredPreviewOpen;
    }

    private void DetachPreviewToWindow()
    {
        if (IsPreviewDetached || !CanPreviewActiveWorkspace) return;
        _userPreferredPreviewOpen = true;
        IsPreviewVisible = true;
        IsPreviewDetached = true;
        RequestOpenDetachedPreviewWindow?.Invoke();
    }

    private void SyncPreviewVisibilityForActiveTab()
    {
        bool canPreview = CanPreviewActiveWorkspace;
        OnPropertyChanged(nameof(CanPreviewActiveWorkspace));
        OnPropertyChanged(nameof(CanDetachPreview));

        if (!_isPreviewDetached)
        {
            IsPreviewVisible = canPreview && _userPreferredPreviewOpen;
        }
    }

    private void ToggleAllBase64InActiveTab()
    {
        if (_activeTab == null || _activeTab.Base64BlobCount <= 0) return;
        bool shouldCollapse = !ActiveTabAllBase64Collapsed;
        _ = SendToEditorAsync(new
        {
            type = "toggleAllBase64",
            tabId = _activeTab.Id,
            collapse = shouldCollapse
        });
    }

    private void CreateStarterWelcomeTab()
    {
        CreateConfiguredStartupTabs();
    }

    public void CreateConfiguredStartupTabs()
    {
        string mode = (_settings.StartupDocumentMode ?? "demo").Trim().ToLowerInvariant();

        if (mode == "custom_file" &&
            !string.IsNullOrWhiteSpace(_settings.StartupCustomFilePath) &&
            File.Exists(_settings.StartupCustomFilePath))
        {
            try
            {
                var customTab = DocumentTab.FromDisk(_settings.StartupCustomFilePath);
                Tabs.Add(customTab);
                if (customTab.Language == "html")
                {
                    _lastHtmlTab = customTab;
                }
                ActiveTab = customTab;
                return;
            }
            catch
            {
                // Fall back safely to blank HTML if custom file could not be read
                mode = "blank_html";
            }
        }

        if (mode == "blank_html")
        {
            CreateBlankStarterTabForTypeKey("html");
            return;
        }

        if (mode == "blank_type")
        {
            CreateBlankStarterTabForTypeKey(_settings.StartupBlankTypeKey);
            return;
        }

        // Default ("demo"): Three-tab Rainbow Splatter Trail workspace (index.html + style.css + script.js)
        // Materialize starter files into %LOCALAPPDATA%\minK\StarterDemo so closing style.css or script.js
        // keeps rendering their effects from disk (and allows reopening via editor hyperlinks) unless deleted from disk.
        string? stagedDemoDir = StarterDemoCatalog.EnsureStagedFilesOnDisk();

        var htmlTab = new DocumentTab
        {
            Title = StarterDemoCatalog.HtmlFileName,
            Language = "html",
            CompanionBaseDirectory = stagedDemoDir,
            SavedContent = StarterDemoCatalog.HtmlContent,
            Content = StarterDemoCatalog.HtmlContent,
            IsDirty = false,
            IsStarterWelcomeTab = true,
            IsStarterDemoHtml = true
        };
        htmlTab.RefreshCollapsibleEmbedCounts();

        var cssTab = new DocumentTab
        {
            Title = StarterDemoCatalog.CssFileName,
            Language = "css",
            CompanionBaseDirectory = stagedDemoDir,
            SavedContent = StarterDemoCatalog.CssContent,
            Content = StarterDemoCatalog.CssContent,
            IsDirty = false,
            IsStarterWelcomeTab = true,
            IsStarterDemoHtml = false
        };
        cssTab.RefreshCollapsibleEmbedCounts();

        var jsTab = new DocumentTab
        {
            Title = StarterDemoCatalog.JsFileName,
            Language = "javascript",
            CompanionBaseDirectory = stagedDemoDir,
            SavedContent = StarterDemoCatalog.JsContent,
            Content = StarterDemoCatalog.JsContent,
            IsDirty = false,
            IsStarterWelcomeTab = true,
            IsStarterDemoHtml = false
        };
        jsTab.RefreshCollapsibleEmbedCounts();

        Tabs.Add(htmlTab);
        Tabs.Add(cssTab);
        Tabs.Add(jsTab);
        _lastHtmlTab = htmlTab;
        ActiveTab = htmlTab;
    }

    private void CreateBlankStarterTabForTypeKey(string? typeKey)
    {
        var spec = NewFileTypeCatalog.ResolveByKeyOrDefault(typeKey, _settings.FileTypeUsageCounts);
        int num = _untitledCounter++;
        string title = spec.DefaultExtension.StartsWith(".", StringComparison.Ordinal)
            ? $"untitled-{num}{spec.DefaultExtension}"
            : $"{spec.DefaultExtension}-{num}";

        var tab = new DocumentTab
        {
            Title = title,
            Language = spec.MonacoLanguage,
            SavedContent = "",
            Content = "",
            IsDirty = false,
            IsStarterWelcomeTab = true,
            IsStarterDemoHtml = false
        };

        Tabs.Add(tab);
        if (tab.Language == "html")
        {
            _lastHtmlTab = tab;
        }
        ActiveTab = tab;
    }

    public void CreateNewUntitledTab()
    {
        CreateNewUntitledTabForType(null);
    }

    public void CreateNewUntitledTabForType(string? typeKey)
    {
        var spec = NewFileTypeCatalog.ResolveByKeyOrDefault(typeKey, _settings.FileTypeUsageCounts);
        RecordFileTypeUsage(spec.TypeKey, persistSettings: true);

        int num = _untitledCounter++;
        string title = spec.DefaultExtension.StartsWith(".", StringComparison.Ordinal)
            ? $"untitled-{num}{spec.DefaultExtension}"
            : $"{spec.DefaultExtension}-{num}";

        var tab = new DocumentTab
        {
            Title = title,
            Language = spec.MonacoLanguage,
            SavedContent = "",
            Content = "",
            IsDirty = false
        };
        Tabs.Add(tab);
        ActiveTab = tab;
    }

    private void CreateFallbackEmptyTab()
    {
        // When all open tabs are procedurally closed without the user choosing to exit minK,
        // restore the user's configured startup document (demo trio, blank HTML, blank chosen type, or custom file).
        CreateConfiguredStartupTabs();
    }

    public IReadOnlyList<NewFileTypeOption> GetOrderedNewFileTypes()
        => NewFileTypeCatalog.GetOrdered(_settings.FileTypeUsageCounts);

    public IReadOnlyList<RecentFileMenuEntry> GetRecentFileEntries()
    {
        var list = new List<RecentFileMenuEntry>();
        if (_settings.RecentFiles == null || _settings.RecentFiles.Count == 0)
        {
            return list;
        }

        foreach (string rawPath in _settings.RecentFiles)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) continue;
            if (!File.Exists(rawPath)) continue;

            string fileName = Path.GetFileName(rawPath);
            string dir = Path.GetDirectoryName(rawPath) ?? "";
            string shortDir = ShortenDirectoryForMenu(dir);
            string icon = NewFileTypeCatalog.GetFileIcon(rawPath);
            list.Add(new RecentFileMenuEntry(rawPath, fileName, shortDir, icon));
        }
        return list;
    }

    public void OpenRecentFile(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return;

        if (!File.Exists(fullPath))
        {
            _settings.RecentFiles?.RemoveAll(p => string.Equals(p, fullPath, StringComparison.OrdinalIgnoreCase));
            OnPropertyChanged(nameof(HasRecentFiles));
            QueueSaveSettings();
            return;
        }

        OpenFileReplacingWelcomeIfUntouched(fullPath);
    }

    public void ClearRecentFiles()
    {
        _settings.RecentFiles = new List<string>();
        OnPropertyChanged(nameof(HasRecentFiles));
        QueueSaveSettings();
    }

    private List<DocumentTab> SnapshotUntouchedWelcomeTabs()
    {
        if (Tabs.Count > 0 && Tabs.All(t => t.IsStarterWelcomeTab && !t.IsDirty && t.FilePath == null))
        {
            return Tabs.ToList();
        }
        return new List<DocumentTab>();
    }

    private void DismissReplacedWelcomeTabs(List<DocumentTab> starters)
    {
        if (starters.Count == 0 || Tabs.Count <= starters.Count) return;

        foreach (var s in starters)
        {
            if (Tabs.Count > 1 && Tabs.Contains(s))
            {
                CloseTabCore(s, recordInRecentlyClosed: false);
            }
        }
    }

    private void OpenFileReplacingWelcomeIfUntouched(string fullPath)
    {
        var starters = SnapshotUntouchedWelcomeTabs();
        OpenFileFromPath(fullPath);
        DismissReplacedWelcomeTabs(starters);
    }

    private void RecordRecentFileAndUsage(string fullPath, string? monacoLanguage = null)
    {
        try
        {
            string normalized = Path.GetFullPath(fullPath);
            _settings.RecentFiles ??= new List<string>();
            _settings.RecentFiles.RemoveAll(p => string.Equals(p, normalized, StringComparison.OrdinalIgnoreCase));
            _settings.RecentFiles.Insert(0, normalized);
            if (_settings.RecentFiles.Count > MaxRecentFiles)
            {
                _settings.RecentFiles.RemoveRange(MaxRecentFiles, _settings.RecentFiles.Count - MaxRecentFiles);
            }

            string typeKey = NewFileTypeCatalog.InferTypeKey(normalized, monacoLanguage);
            RecordFileTypeUsage(typeKey, persistSettings: false);

            OnPropertyChanged(nameof(HasRecentFiles));
            QueueSaveSettings();
        }
        catch
        {
        }
    }

    private void RecordFileTypeUsage(string? typeKey, bool persistSettings)
    {
        if (string.IsNullOrWhiteSpace(typeKey)) return;
        string key = typeKey.Trim().ToLowerInvariant();
        _settings.FileTypeUsageCounts ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        int existing = 0;
        string? matchingKey = _settings.FileTypeUsageCounts.Keys
            .FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        if (matchingKey != null)
        {
            existing = Math.Max(0, _settings.FileTypeUsageCounts[matchingKey]);
            _settings.FileTypeUsageCounts.Remove(matchingKey);
        }

        _settings.FileTypeUsageCounts[key] = existing + 1;

        if (persistSettings)
        {
            QueueSaveSettings();
        }
    }

    private void QueueSaveSettings()
    {
        var snapshot = _settings.Clone();
        _ = Task.Run(() =>
        {
            try { _settingsService.Save(snapshot); } catch { }
        });
    }

    private static string ShortenDirectoryForMenu(string dir)
    {
        if (string.IsNullOrEmpty(dir)) return "";
        string userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(userHome) &&
            dir.StartsWith(userHome, StringComparison.OrdinalIgnoreCase))
        {
            dir = "~" + dir[userHome.Length..];
        }

        if (dir.Length <= 44) return dir;
        return "…" + dir[^43..];
    }

    public void ApplyThermalSnapshot(ThermalSnapshot snapshot)
    {
        _latestThermalSnapshot = snapshot;
        NotifyThermalIndicatorProperties();
    }

    private void NotifyThermalIndicatorProperties()
    {
        OnPropertyChanged(nameof(LatestThermalSnapshot));
        OnPropertyChanged(nameof(CurrentThermalHeatLevel));
        OnPropertyChanged(nameof(HasGpuTempReading));
        OnPropertyChanged(nameof(GpuTempBadgeText));
        OnPropertyChanged(nameof(GpuTempTextBrush));
        OnPropertyChanged(nameof(ThermalBadgeBackgroundBrush));
        OnPropertyChanged(nameof(ThermalBadgeBorderBrush));
        OnPropertyChanged(nameof(ThermalIndicatorTooltip));
    }

    public void StartLiveThermalPolling()
    {
        StopLiveThermalPolling();
        var cts = new CancellationTokenSource();
        _thermalPollCts = cts;
        var ct = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                var initial = _thermalMonitor.ReadCurrentSnapshot();
                await Dispatcher.UIThread.InvokeAsync(() => ApplyThermalSnapshot(initial));

                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
                while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                {
                    var snap = _thermalMonitor.ReadCurrentSnapshot();
                    await Dispatcher.UIThread.InvokeAsync(() => ApplyThermalSnapshot(snap));
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
            }
        }, ct);
    }

    public void StopLiveThermalPolling()
    {
        _thermalPollCts?.Cancel();
        _thermalPollCts?.Dispose();
        _thermalPollCts = null;
    }

    public void OpenStartupFiles(string[]? args)
    {
        string[] resolvedPaths = SingleInstanceService.ResolveCliPaths(args, Environment.CurrentDirectory);
        if (resolvedPaths.Length == 0) return;

        var starters = SnapshotUntouchedWelcomeTabs();
        bool openedFile = false;

        foreach (string fullPath in resolvedPaths)
        {
            if (Directory.Exists(fullPath))
            {
                LoadFolder(fullPath);
                string indexCandidate = Path.Combine(fullPath, "index.html");
                if (!openedFile && File.Exists(indexCandidate))
                {
                    OpenFileFromPath(indexCandidate);
                    openedFile = true;
                }
            }
            else if (File.Exists(fullPath))
            {
                OpenFileFromPath(fullPath);
                openedFile = true;
            }
            else
            {
                string fileName = Path.GetFileName(fullPath);
                if (!string.IsNullOrWhiteSpace(fileName) &&
                    fileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                {
                    OpenFileFromPath(fullPath, allowCreateNew: true);
                    openedFile = true;
                }
            }
        }

        if (openedFile)
        {
            DismissReplacedWelcomeTabs(starters);
        }
    }

    private async Task OpenFilesInteractiveAsync()
    {
        if (PickOpenFilesDialog == null) return;
        string[]? paths = await PickOpenFilesDialog();
        if (paths == null || paths.Length == 0) return;

        var starters = SnapshotUntouchedWelcomeTabs();
        foreach (string path in paths)
        {
            OpenFileFromPath(path);
        }
        DismissReplacedWelcomeTabs(starters);
    }

    public void OpenFileFromPath(string fullPath, bool allowCreateNew = false)
    {
        bool exists = File.Exists(fullPath);
        if (!exists && (!allowCreateNew || Directory.Exists(fullPath))) return;

        var existing = Tabs.FirstOrDefault(t =>
            string.Equals(t.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            if (exists && !existing.IsDirty)
            {
                try
                {
                    var refreshed = DocumentTab.FromDisk(fullPath);
                    if (existing.Content != refreshed.Content)
                    {
                        existing.SavedContent = refreshed.SavedContent;
                        existing.Content = refreshed.Content;
                        existing.Base64BlobCount = refreshed.Base64BlobCount;
                        existing.CollapsibleSvgCount = refreshed.CollapsibleSvgCount;
                        _ = SendToEditorAsync(new { type = "closeTab", tabId = existing.Id });
                        if (ActiveTab == existing)
                        {
                            _ = SyncActiveTabToMonacoAsync(existing);
                            _ = RefreshPreviewImmediateAsync();
                        }
                    }
                }
                catch
                {
                }
            }
            if (exists)
            {
                RecordRecentFileAndUsage(fullPath, existing.Language);
            }
            ActiveTab = existing;
            return;
        }

        try
        {
            var tab = exists
                ? DocumentTab.FromDisk(fullPath)
                : DocumentTab.ForNewPath(fullPath);

            // If opening a companion JS/CSS chat snippet whose linked host HTML snippet isn't open yet,
            // load the linked HTML host tab in the background so Live Preview works immediately.
            if (tab.IsWebCompanion)
            {
                string? linkedHtmlPath = ChatSnippetManifestService.TryGetLinkedHostHtmlPath(fullPath);
                if (!string.IsNullOrEmpty(linkedHtmlPath) &&
                    !Tabs.Any(t => string.Equals(t.FilePath, linkedHtmlPath, StringComparison.OrdinalIgnoreCase)))
                {
                    try
                    {
                        var hostHtmlTab = DocumentTab.FromDisk(linkedHtmlPath);
                        Tabs.Add(hostHtmlTab);
                        _lastHtmlTab = hostHtmlTab;
                    }
                    catch
                    {
                    }
                }
            }

            Tabs.Add(tab);
            if (exists)
            {
                RecordRecentFileAndUsage(fullPath, tab.Language);
            }
            ActiveTab = tab;
        }
        catch
        {
            // Ignore unreadable binary/locked file
        }
    }

    private async Task OpenFolderInteractiveAsync()
    {
        if (PickOpenFolderDialog == null) return;
        string? folder = await PickOpenFolderDialog();
        if (!string.IsNullOrEmpty(folder))
        {
            LoadFolder(folder);
        }
    }

    public void LoadFolder(string folderPath)
    {
        if (!Directory.Exists(folderPath)) return;

        _openedFolderPath = Path.GetFullPath(folderPath);
        FolderFiles.Clear();
        string trimmedFolder = folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string folderLabel = Path.GetFileName(trimmedFolder);
        OpenedFolderName = (string.IsNullOrEmpty(folderLabel) ? folderPath : folderLabel).ToUpperInvariant();

        var allowedExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".html", ".htm", ".xhtml", ".css", ".scss", ".less",
            ".js", ".mjs", ".cjs", ".jsx", ".ts", ".tsx",
            ".json", ".jsonc", ".webmanifest", ".py", ".pyw",
            ".md", ".markdown", ".svg", ".xml", ".yaml", ".yml",
            ".txt", ".ini", ".cfg", ".conf", ".toml", ".env",
            ".sh", ".ps1", ".bat", ".cmd", ".sql", ".cs",
            ".c", ".h", ".cpp", ".cxx", ".cc", ".hpp", ".hxx",
            ".rs", ".go", ".lua", ".java", ".kt", ".kts",
            ".swift", ".dart", ".php", ".rb", ".wgsl", ".graphql", ".gql"
        };

        try
        {
            var files = Directory.GetFiles(folderPath)
                .Where(f => allowedExts.Contains(Path.GetExtension(f)) ||
                            string.Equals(Path.GetFileName(f), "Dockerfile", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(Path.GetFileName(f), "LICENSE", StringComparison.OrdinalIgnoreCase))
                .OrderBy(Path.GetFileName);

            foreach (string file in files)
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                string icon = ext switch
                {
                    ".html" or ".htm" or ".xhtml" => "🌐",
                    ".css" or ".scss" or ".less" => "🎨",
                    ".js" or ".mjs" or ".cjs" or ".jsx" or ".ts" or ".tsx" => "⚡",
                    ".py" or ".pyw" => "🐍",
                    ".json" or ".jsonc" or ".webmanifest" => "{ }",
                    ".md" or ".markdown" => "📝",
                    _ => "📄"
                };

                FolderFiles.Add(new ExplorerFileItem
                {
                    Name = Path.GetFileName(file),
                    FullPath = file,
                    Icon = icon
                });
            }

            IsExplorerVisible = true;
        }
        catch
        {
            // Ignore directory enumeration permission errors
        }
    }

    private async Task SaveActiveFileAsync()
    {
        if (_activeTab == null) return;

        if (string.IsNullOrEmpty(_activeTab.FilePath))
        {
            await SaveActiveFileAsAsync();
            return;
        }

        await WriteTabToDiskAsync(_activeTab, _activeTab.FilePath);
    }

    private async Task SaveActiveFileAsAsync()
    {
        if (_activeTab == null || PickSaveFileDialog == null) return;

        string? chosenPath = await PickSaveFileDialog(_activeTab.Title);
        if (string.IsNullOrEmpty(chosenPath)) return;

        string prevLang = _activeTab.Language;
        await WriteTabToDiskAsync(_activeTab, chosenPath);

        if (_activeTab.Language != prevLang)
        {
            await SendToEditorAsync(new
            {
                type = "setLanguage",
                tabId = _activeTab.Id,
                language = _activeTab.Language
            });
        }
    }

    private async Task WriteTabToDiskAsync(DocumentTab tab, string targetPath)
    {
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        string contentToWrite = tab.Content;
        string? parentDir = Path.GetDirectoryName(targetPath);
        await Task.Run(() =>
        {
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }
            File.WriteAllText(targetPath, contentToWrite, utf8NoBom);
        });

        tab.MarkSaved(targetPath);
        _saveRevision++;
        RecordRecentFileAndUsage(targetPath, tab.Language);

        if (tab.Language == "html")
        {
            _lastHtmlTab = tab;
        }

        SyncPreviewVisibilityForActiveTab();
        NotifyActiveTabComputedProperties();
        await RefreshPreviewImmediateAsync();
    }

    public async Task<bool> SaveSpecificTabAsync(DocumentTab tab)
    {
        if (tab == null) return false;

        if (!string.IsNullOrEmpty(tab.FilePath))
        {
            await WriteTabToDiskAsync(tab, tab.FilePath);
            return !tab.IsDirty;
        }

        if (PickSaveFileDialog == null) return false;
        string? chosenPath = await PickSaveFileDialog(tab.Title);
        if (string.IsNullOrEmpty(chosenPath)) return false;

        string prevLang = tab.Language;
        await WriteTabToDiskAsync(tab, chosenPath);

        if (tab.Language != prevLang)
        {
            await SendToEditorAsync(new
            {
                type = "setLanguage",
                tabId = tab.Id,
                language = tab.Language
            });
        }

        return !tab.IsDirty;
    }

    private void CloseTab(DocumentTab? tab)
    {
        if (tab == null) return;

        bool hasUiHooks = ConfirmLastTabCloseAppDialog != null ||
                          ConfirmDirtyTabCloseDialog != null ||
                          PromptStartupChoiceOnDemoCloseDialog != null;
        if (!hasUiHooks)
        {
            CloseTabCore(tab, recordInRecentlyClosed: true);
            return;
        }

        _ = CloseTabInteractiveAsync(tab);
    }

    public async Task CloseTabInteractiveAsync(DocumentTab? tab)
    {
        if (tab == null || !Tabs.Contains(tab)) return;

        // 1. Clicking X (or Ctrl+W) on the ONLY open tab -> prompt to close minK
        //    (branching to "Save changes to [filename] and close minK?" when modified)
        if (Tabs.Count == 1)
        {
            if (ConfirmLastTabCloseAppDialog != null)
            {
                var decision = await ConfirmLastTabCloseAppDialog(tab.IsDirty, tab.Title);
                if (decision == Views.TabCloseUserDecision.Cancel)
                {
                    return;
                }

                if (decision == Views.TabCloseUserDecision.SaveAndProceed)
                {
                    bool saved = await SaveSpecificTabAsync(tab);
                    if (!saved)
                    {
                        return; // User canceled Save As dialog -> abort closing minK
                    }
                }
            }

            if (tab.IsStarterDemoHtml && !_settings.HasConfiguredStartupDocument && PromptStartupChoiceOnDemoCloseDialog != null)
            {
                var choice = await PromptStartupChoiceOnDemoCloseDialog(_settings);
                if (choice == null)
                {
                    return;
                }
                ApplyAndPersistStartupChoice(choice);
                tab.IsStarterDemoHtml = false;
            }

            RequestGracefulShutdown?.Invoke();
            return;
        }

        // 2. Multi-tab close: if this tab has unsaved modifications, ask to save before closing tab
        if (tab.IsDirty && ConfirmDirtyTabCloseDialog != null)
        {
            var decision = await ConfirmDirtyTabCloseDialog(tab.Title);
            if (decision == Views.TabCloseUserDecision.Cancel)
            {
                return;
            }

            if (decision == Views.TabCloseUserDecision.SaveAndProceed)
            {
                bool saved = await SaveSpecificTabAsync(tab);
                if (!saved)
                {
                    return;
                }
            }
        }

        // 3. Closing the starter demo HTML tab (specifically HTML, not companion CSS/JS) triggers
        //    the mandatory future-window startup document choice modal if not yet configured
        if (tab.IsStarterDemoHtml && !_settings.HasConfiguredStartupDocument && PromptStartupChoiceOnDemoCloseDialog != null)
        {
            var choice = await PromptStartupChoiceOnDemoCloseDialog(_settings);
            if (choice == null)
            {
                return; // Keep Demo Open
            }

            ApplyAndPersistStartupChoice(choice);
            tab.IsStarterDemoHtml = false;
        }

        CloseTabCore(tab, recordInRecentlyClosed: true);
    }

    public void ApplyAndPersistStartupChoice(Views.StartupDocumentChoiceResult choice)
    {
        _settings.HasConfiguredStartupDocument = true;
        _settings.StartupDocumentMode = choice.Mode;
        _settings.StartupBlankTypeKey = choice.BlankTypeKey;
        _settings.StartupCustomFilePath = choice.CustomFilePath;
        try
        {
            _settingsService.Save(_settings.Clone());
        }
        catch
        {
            QueueSaveSettings();
        }
    }

    public void CloseAllTabsProcedurally()
    {
        foreach (var tab in Tabs.ToList())
        {
            _ = SendToEditorAsync(new { type = "closeTab", tabId = tab.Id });
        }
        Tabs.Clear();
        _lastHtmlTab = null;
        CreateFallbackEmptyTab();
    }

    private void CloseTabCore(DocumentTab? tab, bool recordInRecentlyClosed)
    {
        if (tab == null) return;

        int idx = Tabs.IndexOf(tab);
        if (idx < 0) return;

        if (recordInRecentlyClosed &&
            (!string.IsNullOrWhiteSpace(tab.FilePath) || !string.IsNullOrWhiteSpace(tab.Content)))
        {
            if (!string.IsNullOrWhiteSpace(tab.FilePath))
            {
                for (int i = RecentlyClosedTabs.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(RecentlyClosedTabs[i].FilePath, tab.FilePath, StringComparison.OrdinalIgnoreCase))
                    {
                        RecentlyClosedTabs.RemoveAt(i);
                    }
                }
            }

            RecentlyClosedTabs.Insert(0, new RecentlyClosedTabRecord(
                Guid.NewGuid().ToString("N"),
                tab.Title,
                tab.FilePath,
                tab.Language,
                tab.Content ?? "",
                DateTimeOffset.UtcNow,
                tab.CompanionBaseDirectory));

            while (RecentlyClosedTabs.Count > MaxRecentFiles)
            {
                RecentlyClosedTabs.RemoveAt(RecentlyClosedTabs.Count - 1);
            }
        }

        _ = SendToEditorAsync(new { type = "closeTab", tabId = tab.Id });
        Tabs.RemoveAt(idx);

        if (_lastHtmlTab == tab)
        {
            _lastHtmlTab = Tabs.FirstOrDefault(t => t.Language == "html");
        }

        if (Tabs.Count == 0)
        {
            CreateFallbackEmptyTab();
        }
        else if (ActiveTab == tab)
        {
            int nextIdx = Math.Clamp(idx - 1, 0, Tabs.Count - 1);
            ActiveTab = Tabs[nextIdx];
        }
        else
        {
            SyncPreviewVisibilityForActiveTab();
            NotifyActiveTabComputedProperties();
            _ = RefreshPreviewImmediateAsync();
        }
    }

    public void ReopenLastClosedTab()
    {
        if (RecentlyClosedTabs.Count > 0)
        {
            ReopenClosedTab(RecentlyClosedTabs[0]);
        }
    }

    public void ReopenClosedTab(RecentlyClosedTabRecord? record)
    {
        if (record == null) return;
        RecentlyClosedTabs.Remove(record);

        if (!string.IsNullOrWhiteSpace(record.FilePath) && File.Exists(record.FilePath))
        {
            OpenFileReplacingWelcomeIfUntouched(record.FilePath);
            return;
        }

        var restored = new DocumentTab
        {
            Title = record.Title,
            FilePath = record.FilePath,
            CompanionBaseDirectory = record.CompanionBaseDirectory,
            Language = record.Language,
            SavedContent = string.IsNullOrEmpty(record.FilePath) ? "" : record.LastContentSnapshot,
            Content = record.LastContentSnapshot
        };
        restored.RefreshCollapsibleEmbedCounts();
        if (string.IsNullOrEmpty(record.FilePath) && string.IsNullOrEmpty(record.LastContentSnapshot))
        {
            restored.IsDirty = false;
        }

        Tabs.Add(restored);
        ActiveTab = restored;
    }

    public (IReadOnlyList<DocumentTab> OpenMatches, IReadOnlyList<RecentlyClosedTabRecord> ClosedMatches) QueryTabSwitcher(string? searchQuery)
    {
        string q = (searchQuery ?? "").Trim();
        bool hasQuery = q.Length > 0;

        var openMatches = Tabs
            .Where(t => !hasQuery ||
                        t.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        (t.FilePath != null && t.FilePath.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                        t.LanguageDisplay.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var closedPool = new List<RecentlyClosedTabRecord>(RecentlyClosedTabs);

        // Supplement with recent files from disk that aren't currently open or already in RecentlyClosedTabs
        foreach (var rec in GetRecentFileEntries())
        {
            bool isOpen = Tabs.Any(t => string.Equals(t.FilePath, rec.FullPath, StringComparison.OrdinalIgnoreCase));
            bool inClosed = closedPool.Any(c => string.Equals(c.FilePath, rec.FullPath, StringComparison.OrdinalIgnoreCase));
            if (!isOpen && !inClosed)
            {
                DateTimeOffset diskWriteUtc = DateTimeOffset.UtcNow;
                try { diskWriteUtc = File.GetLastWriteTimeUtc(rec.FullPath); } catch { }
                closedPool.Add(new RecentlyClosedTabRecord(
                    "disk:" + rec.FullPath,
                    rec.FileName,
                    rec.FullPath,
                    NewFileTypeCatalog.InferTypeKey(rec.FullPath),
                    "",
                    diskWriteUtc));
            }
        }

        var closedMatches = closedPool
            .Where(c => !Tabs.Any(t => !string.IsNullOrEmpty(c.FilePath) &&
                                       string.Equals(t.FilePath, c.FilePath, StringComparison.OrdinalIgnoreCase)))
            .Where(c => !hasQuery ||
                        c.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        (c.FilePath != null && c.FilePath.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                        c.Language.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Take(12)
            .ToList();

        return (openMatches, closedMatches);
    }

    private void SetActiveLanguage(string? language)
    {
        if (_activeTab == null || string.IsNullOrWhiteSpace(language)) return;
        _activeTab.Language = language;
        RecordFileTypeUsage(NewFileTypeCatalog.InferTypeKey(_activeTab.Title, language), persistSettings: true);
        if (language == "html")
        {
            _lastHtmlTab = _activeTab;
        }
        SyncPreviewVisibilityForActiveTab();
        NotifyActiveTabComputedProperties();
        _ = SendToEditorAsync(new
        {
            type = "setLanguage",
            tabId = _activeTab.Id,
            language = _activeTab.Language
        });
        _ = RefreshPreviewImmediateAsync();
    }

    private void OnActiveTabPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentTab.IsDirty) or
            nameof(DocumentTab.Title) or
            nameof(DocumentTab.PendingHunkCount) or
            nameof(DocumentTab.Language) or
            nameof(DocumentTab.Base64BlobCount) or
            nameof(DocumentTab.Base64CollapsedCount) or
            nameof(DocumentTab.CollapsibleSvgCount))
        {
            NotifyActiveTabComputedProperties();
        }
    }

    private void NotifyActiveTabComputedProperties()
    {
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(CursorStatusText));
        OnPropertyChanged(nameof(ActiveLanguageDisplay));
        OnPropertyChanged(nameof(ActiveTabHasPendingDiffs));
        OnPropertyChanged(nameof(ActiveTabCanRestoreTurn));
        OnPropertyChanged(nameof(ActiveTabDiffBannerText));
        OnPropertyChanged(nameof(PreviewTargetTitle));
        OnPropertyChanged(nameof(ChatTargetLabel));
        OnPropertyChanged(nameof(CanPreviewActiveWorkspace));
        OnPropertyChanged(nameof(CanDetachPreview));
        NotifyBase64ComputedProperties();
    }

    private void NotifyBase64ComputedProperties()
    {
        OnPropertyChanged(nameof(ActiveTabHasBase64));
        OnPropertyChanged(nameof(ActiveTabAllBase64Collapsed));
        OnPropertyChanged(nameof(Base64ToggleButtonText));
        OnPropertyChanged(nameof(Base64ToggleTooltipText));
    }

    private Task PushEditorSettingsAsync()
    {
        return SendToEditorAsync(new
        {
            type = "updateSettings",
            fontSize = _settings.FontSize,
            tabSize = _settings.TabSize,
            wordWrap = _settings.WordWrap,
            showMinimap = _settings.ShowMinimap,
            autoClose = _settings.AutoCloseTagsAndBrackets
        });
    }

    private Task SyncActiveTabToMonacoAsync(DocumentTab tab)
    {
        return SendToEditorAsync(new
        {
            type = "switchTab",
            tabId = tab.Id,
            content = tab.Content,
            language = tab.Language
        });
    }

    private Task SendToEditorAsync(object messageObject)
    {
        var surface = EditorSurface;
        if (surface == null) return Task.CompletedTask;
        string json = JsonSerializer.Serialize(messageObject);
        return surface.PostJsonMessageAsync(json);
    }

    private void HandleEditorWebMessage(string rawJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp)) return;
            string? type = typeProp.GetString();

            switch (type)
            {
                case "ready":
                    _ = PushEditorSettingsAsync();
                    if (_activeTab != null)
                    {
                        _ = SyncActiveTabToMonacoAsync(_activeTab);
                    }
                    break;

                case "contentChanged":
                {
                    string? tabId = root.GetProperty("tabId").GetString();
                    string content = root.GetProperty("content").GetString() ?? "";
                    var tab = Tabs.FirstOrDefault(t => t.Id == tabId);
                    if (tab != null)
                    {
                        tab.Content = content;
                        var latestTurn = ChatTurns.LastOrDefault(ct => ct.TargetTabId == tab.Id && ct.HasEdits && !ct.IsReverted);
                        if (latestTurn != null && !latestTurn.IsStreaming)
                        {
                            latestTurn.IsPartiallyModified =
                                DiffAndPatchService.NormalizeLineEndings(content) != latestTurn.SnapshotAfter;
                            if (tab == _activeTab)
                            {
                                OnPropertyChanged(nameof(ActiveTabCanRestoreTurn));
                            }
                        }
                        if (_isLivePreviewMode)
                        {
                            ScheduleDebouncedLivePreview();
                        }
                    }
                    break;
                }

                case "cursorChanged":
                {
                    string? tabId = root.GetProperty("tabId").GetString();
                    var tab = Tabs.FirstOrDefault(t => t.Id == tabId);
                    if (tab != null)
                    {
                        tab.CursorLine = root.GetProperty("line").GetInt32();
                        tab.CursorColumn = root.GetProperty("column").GetInt32();
                        if (tab == _activeTab)
                        {
                            OnPropertyChanged(nameof(CursorStatusText));
                        }
                    }
                    break;
                }

                case "shortcut":
                {
                    string? action = root.GetProperty("action").GetString();
                    switch (action)
                    {
                        case "save": _ = SaveActiveFileAsync(); break;
                        case "saveAs": _ = SaveActiveFileAsAsync(); break;
                        case "openFile": _ = OpenFilesInteractiveAsync(); break;
                        case "newFile": CreateNewUntitledTab(); break;
                        case "closeActiveTab": CloseTab(_activeTab); break;
                        case "reopenClosedTab": ReopenLastClosedTab(); break;
                        case "searchTabs": RequestOpenTabSearchFlyout?.Invoke(); break;
                        case "toggleExplorer": IsExplorerVisible = !IsExplorerVisible; break;
                        case "openPreferences": _ = OpenPreferencesAsync(); break;
                    }
                    break;
                }

                case "hunkResolved":
                {
                    string? tabId = root.GetProperty("tabId").GetString();
                    string? turnId = root.GetProperty("turnId").GetString();
                    string? action = root.TryGetProperty("action", out var actProp) ? actProp.GetString() : null;
                    int pending = root.GetProperty("pendingCount").GetInt32();
                    string content = root.GetProperty("content").GetString() ?? "";

                    var tab = Tabs.FirstOrDefault(t => t.Id == tabId);
                    if (tab != null)
                    {
                        tab.Content = content;
                        tab.PendingHunkCount = pending;
                        if (pending == 0) tab.ActiveTurnId = null;
                    }

                    var turn = ChatTurns.FirstOrDefault(ct => ct.Id == turnId);
                    if (turn != null)
                    {
                        turn.PendingHunkCount = pending;
                        if (action == "reverted")
                        {
                            turn.RevertedHunkCount++;
                        }
                        turn.IsPartiallyModified =
                            DiffAndPatchService.NormalizeLineEndings(content) != turn.SnapshotAfter;
                    }

                    NotifyActiveTabComputedProperties();
                    if (_isLivePreviewMode)
                    {
                        _ = RefreshPreviewImmediateAsync();
                    }
                    break;
                }

                case "turnResolved":
                {
                    string? tabId = root.GetProperty("tabId").GetString();
                    string? turnId = root.GetProperty("turnId").GetString();
                    string? action = root.GetProperty("action").GetString();
                    int pending = root.GetProperty("pendingCount").GetInt32();
                    string content = root.GetProperty("content").GetString() ?? "";

                    var tab = Tabs.FirstOrDefault(t => t.Id == tabId);
                    if (tab != null)
                    {
                        tab.Content = content;
                        tab.PendingHunkCount = pending;
                        if (pending == 0) tab.ActiveTurnId = null;
                    }

                    var turn = ChatTurns.FirstOrDefault(ct => ct.Id == turnId);
                    if (turn != null)
                    {
                        turn.PendingHunkCount = pending;
                        if (action == "revertedTurn")
                        {
                            turn.IsReverted = true;
                            turn.RevertedHunkCount = 0;
                            turn.IsPartiallyModified = false;
                        }
                        else
                        {
                            turn.IsPartiallyModified =
                                DiffAndPatchService.NormalizeLineEndings(content) != turn.SnapshotAfter;
                        }
                    }

                    NotifyActiveTabComputedProperties();
                    if (_isLivePreviewMode)
                    {
                        _ = RefreshPreviewImmediateAsync();
                    }
                    break;
                }

                case "base64StatsChanged":
                {
                    string? tabId = root.GetProperty("tabId").GetString();
                    var tab = Tabs.FirstOrDefault(t => t.Id == tabId);
                    if (tab != null)
                    {
                        tab.Base64BlobCount = root.GetProperty("totalCount").GetInt32();
                        tab.Base64CollapsedCount = root.GetProperty("collapsedCount").GetInt32();
                        if (root.TryGetProperty("svgCount", out var svgProp) && svgProp.ValueKind == JsonValueKind.Number)
                        {
                            tab.CollapsibleSvgCount = svgProp.GetInt32();
                        }
                        if (tab == _activeTab)
                        {
                            NotifyBase64ComputedProperties();
                        }
                    }
                    break;
                }

                case "openLinkedReference":
                {
                    string? tabId = root.TryGetProperty("tabId", out var tid) ? tid.GetString() : null;
                    string? reference = root.TryGetProperty("reference", out var refProp) ? refProp.GetString() : null;
                    var srcTab = !string.IsNullOrEmpty(tabId)
                        ? Tabs.FirstOrDefault(t => t.Id == tabId) ?? _activeTab
                        : _activeTab;
                    _ = OpenLinkedReferenceAsync(reference, srcTab);
                    break;
                }
            }
        }
        catch
        {
            // Ignore malformed interop payload
        }
    }

    private void HandlePreviewWebMessage(string rawJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp)) return;
            string? type = typeProp.GetString();

            if (type == "inspectInCode")
            {
                if (root.TryGetProperty("found", out var foundProp) && !foundProp.GetBoolean())
                {
                    return;
                }

                var target = new HtmlSourceLocator.InspectTarget();
                if (root.TryGetProperty("tagName", out var tagProp))
                {
                    target.TagName = tagProp.GetString() ?? "";
                }

                if (root.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String)
                {
                    target.Id = idProp.GetString();
                }

                if (root.TryGetProperty("classes", out var classesProp) && classesProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var c in classesProp.EnumerateArray())
                    {
                        string? cls = c.GetString();
                        if (!string.IsNullOrWhiteSpace(cls))
                        {
                            target.Classes.Add(cls);
                        }
                    }
                }

                if (root.TryGetProperty("attributes", out var attrsProp) && attrsProp.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in attrsProp.EnumerateObject())
                    {
                        target.Attributes[prop.Name] = prop.Value.GetString() ?? "";
                    }
                }

                if (root.TryGetProperty("textSnippet", out var textProp) && textProp.ValueKind == JsonValueKind.String)
                {
                    target.TextSnippet = textProp.GetString();
                }

                if (root.TryGetProperty("sourceLine", out var lineProp) &&
                    lineProp.ValueKind == JsonValueKind.Number &&
                    lineProp.TryGetInt32(out int srcLine) &&
                    srcLine > 0)
                {
                    target.SourceLine = srcLine;
                }

                NavigateEditorToInspectedElement(target);
            }
        }
        catch
        {
            // Ignore malformed preview message
        }
    }

    public void NavigateEditorToInspectedElement(HtmlSourceLocator.InspectTarget target)
    {
        var targetTab = GetPreviewTargetTab();
        if (targetTab == null) return;

        if (ActiveTab != targetTab)
        {
            ActiveTab = targetTab;
        }

        var match = HtmlSourceLocator.FindBestMatch(targetTab.Content, target);
        if (match.HasValue)
        {
            int line = match.Value.Line;
            int col = match.Value.Column;

            targetTab.CursorLine = line;
            targetTab.CursorColumn = col;
            OnPropertyChanged(nameof(CursorStatusText));

            _ = SendToEditorAsync(new
            {
                type = "revealPosition",
                tabId = targetTab.Id,
                line = line,
                column = col
            });

            EditorSurface?.Focus();
        }
    }

    // --- Live & Saved Chromium Preview Engine ---

    private DocumentTab? GetPreviewTargetTab()
    {
        if (_activeTab == null) return null;

        if (_activeTab.IsDirectlyPreviewable)
        {
            return _activeTab;
        }

        if (_activeTab.IsWebCompanion)
        {
            string? linkedHtmlPath = ChatSnippetManifestService.TryGetLinkedHostHtmlPath(_activeTab.FilePath);
            if (!string.IsNullOrEmpty(linkedHtmlPath))
            {
                var linkedTab = Tabs.FirstOrDefault(t =>
                    string.Equals(t.FilePath, linkedHtmlPath, StringComparison.OrdinalIgnoreCase) &&
                    t.Language == "html");
                if (linkedTab != null)
                {
                    return linkedTab;
                }
            }

            if (_lastHtmlTab != null && Tabs.Contains(_lastHtmlTab) && _lastHtmlTab.Language == "html")
            {
                return _lastHtmlTab;
            }
            return Tabs.FirstOrDefault(t => t.Language == "html");
        }

        return null;
    }

    private IWebSurface? GetActivePreviewSurface()
    {
        if (!_isPreviewVisible) return null;
        return _isPreviewDetached ? DetachedPreviewSurface : DockedPreviewSurface;
    }

    private void ScheduleDebouncedLivePreview()
    {
        _previewDebounceCts?.Cancel();
        var cts = new CancellationTokenSource();
        _previewDebounceCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(150, cts.Token).ConfigureAwait(false);
                if (!cts.Token.IsCancellationRequested)
                {
                    await Dispatcher.UIThread.InvokeAsync(RefreshPreviewImmediateAsync);
                }
            }
            catch (TaskCanceledException)
            {
            }
        });
    }

    public void DisposePreviewDirectoryWatcher()
    {
        try
        {
            if (_previewDirWatcher != null)
            {
                _previewDirWatcher.EnableRaisingEvents = false;
                _previewDirWatcher.Dispose();
                _previewDirWatcher = null;
            }
        }
        catch
        {
        }
        _watchedPreviewDir = null;
    }

    private void SyncPreviewDirectoryWatcher(string? directory)
    {
        string? normalized = !string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory)
            ? Path.GetFullPath(directory)
            : null;

        if (string.Equals(_watchedPreviewDir, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        DisposePreviewDirectoryWatcher();
        if (normalized == null) return;

        try
        {
            var watcher = new FileSystemWatcher(normalized)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
            };

            FileSystemEventHandler onFsChange = (_, e) =>
            {
                if (string.IsNullOrEmpty(e.Name)) return;
                if (e.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
                    e.Name.EndsWith("~", StringComparison.Ordinal))
                {
                    return;
                }
                ScheduleDebouncedLivePreview();
            };

            RenamedEventHandler onFsRename = (_, _) => ScheduleDebouncedLivePreview();

            watcher.Changed += onFsChange;
            watcher.Created += onFsChange;
            watcher.Deleted += onFsChange;
            watcher.Renamed += onFsRename;
            watcher.EnableRaisingEvents = true;

            _previewDirWatcher = watcher;
            _watchedPreviewDir = normalized;
        }
        catch
        {
            // Ignore watcher errors on restricted/network paths
        }
    }

    public async Task<bool> OpenLinkedReferenceAsync(string? rawReference, DocumentTab? explicitSourceTab = null)
    {
        var sourceTab = explicitSourceTab ?? _activeTab;
        if (sourceTab == null ||
            !TryCleanLocalNavigableDocumentPath(rawReference, out string cleanRelativePath, out bool wasRootRelative))
        {
            return false;
        }

        string fileNameOnly = Path.GetFileName(cleanRelativePath);

        // 1. Check minK Chat multi-snippet relational manifest aliases first
        if (!string.IsNullOrEmpty(sourceTab.FilePath))
        {
            var chatCompanions = ChatSnippetManifestService.GetLinkedCompanionsForHtml(sourceTab.FilePath);
            var matchedChatComp = chatCompanions.LastOrDefault(c =>
                c.VirtualAliases.Any(a =>
                    string.Equals(a, cleanRelativePath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, fileNameOnly, StringComparison.OrdinalIgnoreCase)));

            if (matchedChatComp != null)
            {
                var openChatTab = Tabs.FirstOrDefault(t =>
                    !string.IsNullOrEmpty(t.FilePath) &&
                    string.Equals(t.FilePath, matchedChatComp.DiskFullPath, StringComparison.OrdinalIgnoreCase));
                if (openChatTab != null)
                {
                    ActiveTab = openChatTab;
                    EditorSurface?.Focus();
                    return true;
                }

                if (File.Exists(matchedChatComp.DiskFullPath))
                {
                    OpenFileFromPath(matchedChatComp.DiskFullPath);
                    EditorSurface?.Focus();
                    return true;
                }
            }
        }

        // 2. Resolve target full disk path against the source tab's effective directory (or opened workspace folder)
        string? primaryBaseDir = sourceTab.EffectiveDirectory ?? _openedFolderPath;
        if (wasRootRelative && !string.IsNullOrEmpty(_openedFolderPath) && Directory.Exists(_openedFolderPath))
        {
            string rootCandidate = Path.GetFullPath(Path.Combine(_openedFolderPath, cleanRelativePath));
            if (File.Exists(rootCandidate))
            {
                primaryBaseDir = _openedFolderPath;
            }
        }

        string? resolvedFullPath = null;
        if (!string.IsNullOrEmpty(primaryBaseDir))
        {
            try
            {
                resolvedFullPath = Path.GetFullPath(Path.Combine(primaryBaseDir, cleanRelativePath));
            }
            catch
            {
                resolvedFullPath = null;
            }
        }

        // 3. Check if the target document is already open in a tab
        if (!string.IsNullOrEmpty(resolvedFullPath))
        {
            var openDiskMatch = Tabs.FirstOrDefault(t =>
                (!string.IsNullOrEmpty(t.FilePath) &&
                 string.Equals(Path.GetFullPath(t.FilePath), resolvedFullPath, StringComparison.OrdinalIgnoreCase)) ||
                (t.FilePath == null &&
                 !string.IsNullOrEmpty(t.CompanionBaseDirectory) &&
                 string.Equals(Path.GetFullPath(Path.Combine(t.CompanionBaseDirectory, t.Title)), resolvedFullPath, StringComparison.OrdinalIgnoreCase)));

            if (openDiskMatch != null)
            {
                ActiveTab = openDiskMatch;
                EditorSurface?.Focus();
                return true;
            }
        }

        if (sourceTab.FilePath == null)
        {
            var openUnsavedSibling = Tabs.FirstOrDefault(t =>
                t != sourceTab &&
                t.FilePath == null &&
                string.Equals(t.Title, fileNameOnly, StringComparison.OrdinalIgnoreCase));
            if (openUnsavedSibling != null)
            {
                ActiveTab = openUnsavedSibling;
                EditorSurface?.Focus();
                return true;
            }
        }

        // 4. Check if the target file exists on disk
        if (!string.IsNullOrEmpty(resolvedFullPath) && File.Exists(resolvedFullPath))
        {
            // Starter Demo workspace tab (unsaved in-editor, backed by StarterDemo directory on disk)
            if (sourceTab.FilePath == null && !string.IsNullOrEmpty(sourceTab.CompanionBaseDirectory))
            {
                string? diskText = SafeReadFileText(resolvedFullPath);
                if (diskText != null)
                {
                    var starterCompanion = new DocumentTab
                    {
                        Title = Path.GetFileName(resolvedFullPath),
                        CompanionBaseDirectory = sourceTab.CompanionBaseDirectory,
                        SavedContent = diskText,
                        Content = diskText,
                        IsDirty = false,
                        IsStarterWelcomeTab = sourceTab.IsStarterWelcomeTab,
                        IsStarterDemoHtml = false
                    };
                    starterCompanion.DetectLanguage(resolvedFullPath);
                    starterCompanion.RefreshCollapsibleEmbedCounts();
                    Tabs.Add(starterCompanion);
                    ActiveTab = starterCompanion;
                    EditorSurface?.Focus();
                    return true;
                }
            }
            else
            {
                OpenFileFromPath(resolvedFullPath);
                EditorSurface?.Focus();
                return true;
            }
        }

        // 5. File was moved/deleted or not created yet -> offer to create & open it
        if (ConfirmCreateMissingLinkedFileDialog != null)
        {
            string? displayFullPath = sourceTab.FilePath != null ? resolvedFullPath : null;
            bool shouldCreate = await ConfirmCreateMissingLinkedFileDialog(cleanRelativePath, displayFullPath);
            if (shouldCreate)
            {
                if (sourceTab.FilePath != null && !string.IsNullOrEmpty(resolvedFullPath))
                {
                    var createdTab = DocumentTab.ForNewPath(resolvedFullPath);
                    Tabs.Add(createdTab);
                    ActiveTab = createdTab;
                }
                else
                {
                    var untitledTab = new DocumentTab
                    {
                        Title = string.IsNullOrWhiteSpace(fileNameOnly) ? "untitled.txt" : fileNameOnly,
                        CompanionBaseDirectory = sourceTab.CompanionBaseDirectory,
                        SavedContent = "",
                        Content = "",
                        IsDirty = false
                    };
                    untitledTab.DetectLanguage(untitledTab.Title);
                    Tabs.Add(untitledTab);
                    ActiveTab = untitledTab;
                }
                EditorSurface?.Focus();
                return true;
            }
        }

        return false;
    }

    private static readonly HashSet<string> BinaryNonEditableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".ico", ".bmp", ".avif", ".tiff", ".tif",
        ".woff", ".woff2", ".ttf", ".otf", ".eot",
        ".mp3", ".wav", ".ogg", ".flac", ".aac", ".m4a",
        ".mp4", ".webm", ".mov", ".avi", ".mkv",
        ".pdf", ".zip", ".gz", ".tar", ".7z", ".rar",
        ".exe", ".dll", ".pdb", ".bin", ".wasm"
    };

    public static bool TryCleanLocalNavigableDocumentPath(
        string? rawReference,
        out string cleanRelativePath,
        out bool wasRootRelative)
    {
        cleanRelativePath = "";
        wasRootRelative = false;

        if (!TryCleanLocalReferencePathCore(rawReference, out string cleaned, out bool rootRel))
        {
            return false;
        }

        string ext = Path.GetExtension(cleaned);
        if (!string.IsNullOrEmpty(ext) && BinaryNonEditableExtensions.Contains(ext))
        {
            return false;
        }

        cleanRelativePath = cleaned;
        wasRootRelative = rootRel;
        return true;
    }

    private static bool TryCleanLocalReferencePathCore(
        string? rawReference,
        out string cleanRelativePath,
        out bool wasRootRelative)
    {
        cleanRelativePath = "";
        wasRootRelative = false;
        if (string.IsNullOrWhiteSpace(rawReference)) return false;

        string trimmed = rawReference.Trim();
        if (trimmed.StartsWith("#", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }

        // Reject external or virtual scheme URIs (http:, https:, data:, blob:, mailto:, javascript:, etc.)
        int colonIdx = trimmed.IndexOf(':');
        if (colonIdx > 0)
        {
            bool validSchemePrefix = char.IsLetter(trimmed[0]);
            for (int i = 1; i < colonIdx && validSchemePrefix; i++)
            {
                char c = trimmed[i];
                if (!char.IsLetterOrDigit(c) && c is not ('+' or '-' or '.'))
                {
                    validSchemePrefix = false;
                }
            }
            if (validSchemePrefix)
            {
                return false;
            }
        }

        int qIdx = trimmed.IndexOfAny(new[] { '?', '#' });
        if (qIdx >= 0)
        {
            trimmed = trimmed[..qIdx];
        }

        try
        {
            trimmed = Uri.UnescapeDataString(trimmed).Trim();
        }
        catch
        {
            trimmed = trimmed.Trim();
        }

        if (string.IsNullOrWhiteSpace(trimmed)) return false;
        if (trimmed.Contains("${", StringComparison.Ordinal) ||
            trimmed.Contains("{{", StringComparison.Ordinal))
        {
            return false;
        }

        string normalized = trimmed.Replace('\\', '/');
        if (normalized.StartsWith("/", StringComparison.Ordinal))
        {
            wasRootRelative = true;
            normalized = normalized.TrimStart('/');
        }
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        if (string.IsNullOrWhiteSpace(normalized) || normalized.EndsWith("/", StringComparison.Ordinal))
        {
            return false;
        }

        if (normalized.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return false;
        }

        cleanRelativePath = normalized.Replace('/', Path.DirectorySeparatorChar);
        return true;
    }

    public async Task RefreshPreviewImmediateAsync()
    {
        long gen = Interlocked.Increment(ref _previewRenderGeneration);
        OnPropertyChanged(nameof(PreviewTargetTitle));

        var surface = GetActivePreviewSurface();
        if (surface == null) return;

        surface.SetDefaultBackgroundColor(_isPreviewDarkMode);

        var targetTab = GetPreviewTargetTab();
        if (targetTab == null)
        {
            SyncPreviewDirectoryWatcher(null);
            await surface.NavigateToStringAsync(BuildStatusCardHtml(
                "No Previewable Document Open",
                "Open or switch to an .html, .md, or .svg file tab to preview it in Chromium."));
            return;
        }

        string? filePath = targetTab.FilePath;
        string? assetDir = targetTab.EffectiveDirectory ?? _openedFolderPath;
        bool hasAssetDir = !string.IsNullOrEmpty(assetDir) && Directory.Exists(assetDir);
        SyncPreviewDirectoryWatcher(hasAssetDir ? assetDir : null);
        if (hasAssetDir)
        {
            surface.MapLocalFolder("mink.assets", assetDir!);
        }

        // 1. Markdown Document Preview (.md / .markdown)
        if (targetTab.Language == "markdown")
        {
            if (_isLivePreviewMode)
            {
                string rawMd = targetTab.Content;
                string title = targetTab.Title;
                bool dark = _isPreviewDarkMode;
                string mdHtml = await Task.Run(() =>
                    MarkdownPreviewRenderer.RenderToHtml(rawMd, dark, hasAssetDir, title));
                if (gen != Interlocked.Read(ref _previewRenderGeneration)) return;
                await surface.NavigateToStringAsync(mdHtml);
            }
            else
            {
                if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
                {
                    string title = targetTab.Title;
                    bool dark = _isPreviewDarkMode;
                    string mdHtml = await Task.Run(() =>
                    {
                        string diskMd = File.ReadAllText(filePath);
                        return MarkdownPreviewRenderer.RenderToHtml(diskMd, dark, injectAssetBaseTag: true, title);
                    });
                    if (gen != Interlocked.Read(ref _previewRenderGeneration)) return;
                    await surface.NavigateToStringAsync(mdHtml);
                }
                else if (!string.IsNullOrEmpty(targetTab.SavedContent))
                {
                    string savedMd = targetTab.SavedContent;
                    string title = targetTab.Title;
                    bool dark = _isPreviewDarkMode;
                    string mdHtml = await Task.Run(() =>
                        MarkdownPreviewRenderer.RenderToHtml(savedMd, dark, hasAssetDir, title));
                    if (gen != Interlocked.Read(ref _previewRenderGeneration)) return;
                    await surface.NavigateToStringAsync(mdHtml);
                }
                else
                {
                    await surface.NavigateToStringAsync(BuildStatusCardHtml(
                        "No Saved State Yet",
                        "This Markdown document has not been saved to disk. Press Ctrl+S to save, or toggle to ⚡ Live Edits."));
                }
            }
            return;
        }

        // 2. HTML / SVG Document Preview
        string? targetEffectiveDir = assetDir;
        var openTabSnapshots = Tabs
            .Where(s => s != targetTab &&
                        !string.IsNullOrWhiteSpace(s.Title) &&
                        s.Language is "css" or "scss" or "less" or "javascript" or "typescript")
            .Select(s => (
                s.Title,
                s.FilePath,
                EffectiveDirectory: s.EffectiveDirectory,
                NormalizedLanguage: s.Language is "javascript" or "typescript" ? "javascript" : "css",
                s.Content,
                s.SavedContent))
            .ToList();

        if (_isLivePreviewMode)
        {
            string rawHtml = targetTab.Content;
            bool dark = _isPreviewDarkMode;

            string liveHtml = await Task.Run(() =>
            {
                var companions = BuildCompanionAliasListOffThread(filePath, targetEffectiveDir, openTabSnapshots, useLiveTabContent: true);
                var openDiskTabs = BuildOpenDiskTabsSnapshot(openTabSnapshots, useLiveTabContent: true);
                return BuildLivePreviewHtml(rawHtml, companions, hasAssetDir, dark, targetEffectiveDir, openDiskTabs);
            });

            if (gen != Interlocked.Read(ref _previewRenderGeneration)) return;
            await surface.NavigateToStringAsync(liveHtml);
        }
        else
        {
            if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
            {
                bool dark = _isPreviewDarkMode;
                string renderedSaved = await Task.Run(() =>
                {
                    string diskHtml = SafeReadFileText(filePath) ?? targetTab.SavedContent;
                    var savedCompanions = BuildCompanionAliasListOffThread(filePath, targetEffectiveDir, openTabSnapshots, useLiveTabContent: false);
                    var openDiskTabs = BuildOpenDiskTabsSnapshot(openTabSnapshots, useLiveTabContent: false);
                    return BuildLivePreviewHtml(diskHtml, savedCompanions, injectAssetBaseTag: true, dark, targetEffectiveDir, openDiskTabs);
                });
                if (gen != Interlocked.Read(ref _previewRenderGeneration)) return;
                await surface.NavigateToStringAsync(renderedSaved);
            }
            else if (!string.IsNullOrEmpty(targetTab.SavedContent))
            {
                string saved = targetTab.SavedContent;
                bool dark = _isPreviewDarkMode;
                string renderedSaved = await Task.Run(() =>
                {
                    var savedCompanions = BuildCompanionAliasListOffThread(filePath, targetEffectiveDir, openTabSnapshots, useLiveTabContent: false);
                    var openDiskTabs = BuildOpenDiskTabsSnapshot(openTabSnapshots, useLiveTabContent: false);
                    return BuildLivePreviewHtml(saved, savedCompanions, hasAssetDir, dark, targetEffectiveDir, openDiskTabs);
                });
                if (gen != Interlocked.Read(ref _previewRenderGeneration)) return;
                await surface.NavigateToStringAsync(renderedSaved);
            }
            else
            {
                await surface.NavigateToStringAsync(BuildStatusCardHtml(
                    "No Saved State Yet",
                    "This document has not been saved to disk. Press Ctrl+S to save, or toggle to ⚡ Live Edits."));
            }
        }
    }

    private static List<(string FullPath, string Language, string Content)> BuildOpenDiskTabsSnapshot(
        List<(string Title, string? FilePath, string? EffectiveDirectory, string NormalizedLanguage, string Content, string SavedContent)> openTabs,
        bool useLiveTabContent)
    {
        var list = new List<(string FullPath, string Language, string Content)>();
        foreach (var t in openTabs)
        {
            string? fullPath = null;
            if (!string.IsNullOrEmpty(t.FilePath))
            {
                try { fullPath = Path.GetFullPath(t.FilePath); } catch { }
            }
            else if (!string.IsNullOrEmpty(t.EffectiveDirectory) && !string.IsNullOrEmpty(t.Title))
            {
                try { fullPath = Path.GetFullPath(Path.Combine(t.EffectiveDirectory, t.Title)); } catch { }
            }

            if (string.IsNullOrEmpty(fullPath)) continue;

            if (useLiveTabContent)
            {
                list.Add((fullPath, t.NormalizedLanguage, t.Content));
            }
            else
            {
                string? diskBody = SafeReadFileText(fullPath);
                if (diskBody != null)
                {
                    list.Add((fullPath, t.NormalizedLanguage, diskBody));
                }
            }
        }
        return list;
    }

    private static List<(string Alias, string Language, string Content)> BuildCompanionAliasListOffThread(
        string? htmlFilePath,
        string? targetEffectiveDir,
        List<(string Title, string? FilePath, string? EffectiveDirectory, string NormalizedLanguage, string Content, string SavedContent)> openTabs,
        bool useLiveTabContent)
    {
        var byAlias = new Dictionary<string, (string Alias, string Language, string Content)>(StringComparer.OrdinalIgnoreCase);

        // 1. Open sibling tabs in the same effective workspace directory (or unsaved workspace)
        foreach (var tab in openTabs)
        {
            if (!string.IsNullOrEmpty(targetEffectiveDir) &&
                !string.IsNullOrEmpty(tab.EffectiveDirectory) &&
                !string.Equals(
                    Path.GetFullPath(targetEffectiveDir),
                    Path.GetFullPath(tab.EffectiveDirectory),
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!useLiveTabContent && !string.IsNullOrEmpty(tab.EffectiveDirectory))
            {
                string diskPath = !string.IsNullOrEmpty(tab.FilePath)
                    ? tab.FilePath
                    : Path.Combine(tab.EffectiveDirectory, tab.Title);
                string? diskContent = SafeReadFileText(diskPath);
                if (diskContent != null)
                {
                    byAlias[tab.Title] = (tab.Title, tab.NormalizedLanguage, diskContent);
                }
                continue;
            }

            string tabBody = useLiveTabContent ? tab.Content : tab.SavedContent;
            if (useLiveTabContent || !string.IsNullOrEmpty(tabBody))
            {
                byAlias[tab.Title] = (tab.Title, tab.NormalizedLanguage, tabBody);
            }
        }

        // 2. Chat snippet relational manifest companions (resolves virtual aliases like "script.js" or "style.css"
        //    to snippet-<group>-<n>.js/.css whether open in a tab or sitting alongside on disk, ordered so newer overrides win)
        var linkedCompanions = ChatSnippetManifestService.GetLinkedCompanionsForHtml(htmlFilePath);
        foreach (var comp in linkedCompanions)
        {
            var matchingOpenTab = openTabs.FirstOrDefault(t =>
                !string.IsNullOrEmpty(t.FilePath) &&
                string.Equals(t.FilePath, comp.DiskFullPath, StringComparison.OrdinalIgnoreCase));

            string? resolvedContent = null;
            if (useLiveTabContent)
            {
                resolvedContent = matchingOpenTab.Title != null
                    ? matchingOpenTab.Content
                    : SafeReadFileText(comp.DiskFullPath);
            }
            else
            {
                resolvedContent = SafeReadFileText(comp.DiskFullPath);
            }

            if (resolvedContent == null) continue;

            foreach (string alias in comp.VirtualAliases)
            {
                if (!string.IsNullOrWhiteSpace(alias))
                {
                    byAlias[alias] = (alias, comp.NormalizedLanguage, resolvedContent);
                }
            }
        }

        return byAlias.Values.ToList();
    }

    private static string? SafeReadFileText(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, detectEncodingFromByteOrderMarks: true);
            return sr.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }

    private static string EscapeClosingScriptTagInJs(string jsContent)
    {
        if (string.IsNullOrEmpty(jsContent) ||
            jsContent.IndexOf("</script", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return jsContent;
        }
        return Regex.Replace(jsContent, @"</(script\b)", @"<\/$1", RegexOptions.IgnoreCase);
    }

    private static string RewriteRelativeCssUrlsForBaseDirectory(string cssContent, string cssFileDir, string htmlBaseDir)
    {
        if (string.IsNullOrEmpty(cssContent)) return cssContent;

        string fullCssDir;
        string fullBaseDir;
        try
        {
            fullCssDir = Path.GetFullPath(cssFileDir);
            fullBaseDir = Path.GetFullPath(htmlBaseDir);
        }
        catch
        {
            return cssContent;
        }

        if (string.Equals(fullCssDir, fullBaseDir, StringComparison.OrdinalIgnoreCase) ||
            cssContent.IndexOf("url(", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return cssContent;
        }

        return Regex.Replace(
            cssContent,
            @"\burl\(\s*([""']?)([^""')\r\n]+)\1\s*\)",
            m =>
            {
                string quote = m.Groups[1].Value;
                string rawUrl = m.Groups[2].Value.Trim();
                if (!TryCleanLocalReferencePathCore(rawUrl, out string cleanRel, out bool wasRootRel) || wasRootRel)
                {
                    return m.Value;
                }

                string suffix = "";
                int qIdx = rawUrl.IndexOfAny(new[] { '?', '#' });
                if (qIdx >= 0) suffix = rawUrl[qIdx..];

                try
                {
                    string absAsset = Path.GetFullPath(Path.Combine(fullCssDir, cleanRel));
                    string relToHtml = Path.GetRelativePath(fullBaseDir, absAsset).Replace('\\', '/');
                    if (relToHtml.StartsWith("..", StringComparison.Ordinal))
                    {
                        return m.Value;
                    }
                    return $"url({quote}{relToHtml}{suffix}{quote})";
                }
                catch
                {
                    return m.Value;
                }
            },
            RegexOptions.IgnoreCase);
    }

    public static string BuildLivePreviewHtml(
        string html,
        IReadOnlyList<(string Title, string Language, string Content)> siblings,
        bool injectAssetBaseTag,
        bool isDarkMode = false,
        string? baseDirectory = null,
        IReadOnlyList<(string FullPath, string Language, string Content)>? openDiskTabs = null)
    {
        foreach (var sibling in siblings)
        {
            if (sibling.Language == "css")
            {
                string pattern = $@"<link\b[^>]*href\s*=\s*[""'](?:\./|/)?{Regex.Escape(sibling.Title)}(?:[?#][^""']*)?[""'][^>]*/?>";
                if (Regex.IsMatch(html, pattern, RegexOptions.IgnoreCase))
                {
                    html = Regex.Replace(
                        html,
                        pattern,
                        _ => $"<style>/* Live Companion: {sibling.Title} */\n{sibling.Content}\n</style>",
                        RegexOptions.IgnoreCase);
                }
            }
            else if (sibling.Language == "javascript")
            {
                string pattern = $@"<script\b[^>]*src\s*=\s*[""'](?:\./|/)?{Regex.Escape(sibling.Title)}(?:[?#][^""']*)?[""'][^>]*>\s*</script>";
                if (Regex.IsMatch(html, pattern, RegexOptions.IgnoreCase))
                {
                    string safeJs = EscapeClosingScriptTagInJs(sibling.Content);
                    html = Regex.Replace(
                        html,
                        pattern,
                        m =>
                        {
                            bool isModule = Regex.IsMatch(m.Value, @"\btype\s*=\s*[""']module[""']", RegexOptions.IgnoreCase);
                            string openTag = isModule ? "<script type=\"module\">" : "<script>";
                            return $"{openTag}/* Live Companion: {sibling.Title} */\n{safeJs}\n</script>";
                        },
                        RegexOptions.IgnoreCase);
                }
            }
        }

        // Resolve any remaining local <link rel="stylesheet" href="..."> and <script src="..."></script>
        // against open subfolder tabs or closed files on disk (unless moved or deleted from disk).
        if (!string.IsNullOrEmpty(baseDirectory) && Directory.Exists(baseDirectory))
        {
            string fullBaseDir = Path.GetFullPath(baseDirectory);

            html = Regex.Replace(
                html,
                @"<link\b[^>]*/?>",
                m =>
                {
                    string tag = m.Value;
                    if (!Regex.IsMatch(tag, @"\brel\s*=\s*[""'][^""']*\bstylesheet\b[^""']*[""']", RegexOptions.IgnoreCase))
                    {
                        return tag;
                    }

                    var hrefMatch = Regex.Match(tag, @"\bhref\s*=\s*([""'])([^""']+)\1", RegexOptions.IgnoreCase);
                    if (!hrefMatch.Success)
                    {
                        return tag;
                    }

                    string rawHref = hrefMatch.Groups[2].Value;
                    if (!TryCleanLocalReferencePathCore(rawHref, out string cleanRel, out _))
                    {
                        return tag; // External CDN URL -> leave untouched
                    }

                    string resolvedFull;
                    try
                    {
                        resolvedFull = Path.GetFullPath(Path.Combine(fullBaseDir, cleanRel));
                    }
                    catch
                    {
                        return tag;
                    }

                    string? cssText = null;
                    if (openDiskTabs != null)
                    {
                        var openMatch = openDiskTabs.FirstOrDefault(t =>
                            t.Language == "css" &&
                            string.Equals(t.FullPath, resolvedFull, StringComparison.OrdinalIgnoreCase));
                        if (!string.IsNullOrEmpty(openMatch.FullPath))
                        {
                            cssText = openMatch.Content;
                        }
                    }

                    cssText ??= SafeReadFileText(resolvedFull);
                    string displayRel = cleanRel.Replace('\\', '/');
                    if (cssText == null)
                    {
                        return $"<!-- Missing linked stylesheet (not on disk): {displayRel} -->";
                    }

                    string cssDir = Path.GetDirectoryName(resolvedFull) ?? fullBaseDir;
                    string rewrittenCss = RewriteRelativeCssUrlsForBaseDirectory(cssText, cssDir, fullBaseDir);
                    return $"<style>/* Disk Companion: {displayRel} */\n{rewrittenCss}\n</style>";
                },
                RegexOptions.IgnoreCase);

            html = Regex.Replace(
                html,
                @"<script\b[^>]*\bsrc\s*=\s*([""'])([^""']+)\1[^>]*>\s*</script>",
                m =>
                {
                    string tag = m.Value;
                    string rawSrc = m.Groups[2].Value;
                    if (!TryCleanLocalReferencePathCore(rawSrc, out string cleanRel, out _))
                    {
                        return tag; // External CDN script -> leave untouched
                    }

                    string resolvedFull;
                    try
                    {
                        resolvedFull = Path.GetFullPath(Path.Combine(fullBaseDir, cleanRel));
                    }
                    catch
                    {
                        return tag;
                    }

                    string? jsText = null;
                    if (openDiskTabs != null)
                    {
                        var openMatch = openDiskTabs.FirstOrDefault(t =>
                            t.Language == "javascript" &&
                            string.Equals(t.FullPath, resolvedFull, StringComparison.OrdinalIgnoreCase));
                        if (!string.IsNullOrEmpty(openMatch.FullPath))
                        {
                            jsText = openMatch.Content;
                        }
                    }

                    jsText ??= SafeReadFileText(resolvedFull);
                    string displayRel = cleanRel.Replace('\\', '/');
                    if (jsText == null)
                    {
                        return $"<!-- Missing linked script (not on disk): {displayRel} -->";
                    }

                    bool isModule = Regex.IsMatch(tag, @"\btype\s*=\s*[""']module[""']", RegexOptions.IgnoreCase);
                    string openTag = isModule ? "<script type=\"module\">" : "<script>";
                    string safeJs = EscapeClosingScriptTagInJs(jsText);
                    return $"{openTag}/* Disk Companion: {displayRel} */\n{safeJs}\n</script>";
                },
                RegexOptions.IgnoreCase);
        }

        string extraHeadInjection = "";
        if (injectAssetBaseTag && !html.Contains("<base ", StringComparison.OrdinalIgnoreCase))
        {
            extraHeadInjection += "\n  <base href=\"https://mink.assets/\" />";
        }
        extraHeadInjection += isDarkMode
            ? "\n  <style id=\"__mink_canvas_scheme\">:where(:root){color-scheme:dark;background-color:#1e1e1e;color:#e2e8f0;}</style>"
            : "\n  <style id=\"__mink_canvas_scheme\">:where(:root){color-scheme:light;background-color:#ffffff;color:#000000;}</style>";

        if (!string.IsNullOrEmpty(extraHeadInjection))
        {
            var headMatch = Regex.Match(html, @"<head\b[^>]*>", RegexOptions.IgnoreCase);
            if (headMatch.Success)
            {
                html = html.Insert(headMatch.Index + headMatch.Length, extraHeadInjection);
            }
            else
            {
                html = extraHeadInjection.TrimStart() + "\n" + html;
            }
        }

        return Base64AssetVault.VirtualizeForPreviewHtml(html);
    }

    private static string BuildStatusCardHtml(string title, string subtitle)
    {
        return $$"""
<!DOCTYPE html>
<html>
<head>
  <meta charset="UTF-8" />
  <style>
    body {
      margin: 0;
      height: 100vh;
      display: flex;
      align-items: center;
      justify-content: center;
      background: #1a1a1c;
      color: #9da5b4;
      font-family: 'Segoe UI', system-ui, sans-serif;
      text-align: center;
      padding: 24px;
    }
    .box {
      max-width: 380px;
      background: #252526;
      border: 1px solid #38383d;
      border-radius: 8px;
      padding: 22px 26px;
    }
    h3 { margin: 0 0 8px 0; color: #e2e8f0; font-size: 15px; }
    p { margin: 0; font-size: 12.5px; line-height: 1.5; }
  </style>
</head>
<body>
  <div class="box">
    <h3>{{title}}</h3>
    <p>{{subtitle}}</p>
  </div>
</body>
</html>
""";
    }

    // --- Non-Blocking Local / LAN Ollama Agent & Reversible Turn Pipeline ---

    public async Task CheckOllamaStatusAsync()
    {
        string url = _settings.Ollama.BaseUrl;
        bool online = await Task.Run(() => _ollamaClient.PingAsync(url));
        IsOllamaOnline = online;
    }

    private async Task OpenSettingsAsync()
    {
        if (ShowSettingsDialog == null) return;

        AppSettings? updated = await ShowSettingsDialog(_settings, _ollamaClient);
        if (updated == null) return;

        _settings = updated;
        await Task.Run(() => _settingsService.Save(_settings));

        OnPropertyChanged(nameof(OllamaHeaderSummary));
        OnPropertyChanged(nameof(OllamaEndpointShort));
        OnPropertyChanged(nameof(OllamaStatusBarText));

        await PushEditorSettingsAsync();
        await CheckOllamaStatusAsync();
    }

    private async Task OpenPreferencesAsync()
    {
        if (ShowPreferencesDialog == null) return;

        AppSettings? updated = await ShowPreferencesDialog(_settings);
        if (updated == null) return;

        _settings = updated;
        await Task.Run(() => _settingsService.Save(_settings));

        OnPropertyChanged(nameof(AgentPipelineMode));
        OnPropertyChanged(nameof(AgentPipelineModeLabel));
        OnPropertyChanged(nameof(AgentPipelineModeTooltip));
        OnPropertyChanged(nameof(AgentPipelineModePillBg));
        NotifyThermalIndicatorProperties();
        await PushEditorSettingsAsync();
    }

    private void CycleAgentPipelineMode()
    {
        string next = (_settings.AgentPipelineMode ?? "auto").ToLowerInvariant() switch
        {
            "auto" => "team",
            "team" => "single",
            _ => "auto"
        };
        _settings.AgentPipelineMode = next;
        OnPropertyChanged(nameof(AgentPipelineMode));
        OnPropertyChanged(nameof(AgentPipelineModeLabel));
        OnPropertyChanged(nameof(AgentPipelineModeTooltip));
        OnPropertyChanged(nameof(AgentPipelineModePillBg));
        _ = Task.Run(() => _settingsService.Save(_settings));
    }

    private void ToggleTeamPauseBetweenTurns()
    {
        var gate = _activeTeamGate;
        if (gate == null) return;

        if (gate.IsPauseQueued)
        {
            gate.ResumeTurns();
            IsTeamPauseQueued = false;
        }
        else
        {
            gate.RequestPauseBetweenTurns();
            IsTeamPauseQueued = true;
            if (_activeStreamingTurn != null && string.IsNullOrEmpty(_activeStreamingTurn.InterTurnBanner))
            {
                _activeStreamingTurn.InterTurnBanner = "⏸ Pause queued — will pause right after the active team turn finishes.";
            }
        }
    }

    public void InjectNoteIntoActiveTeamRun()
    {
        var gate = _activeTeamGate;
        string note = ChatInput.Trim();
        if (gate == null || string.IsNullOrEmpty(note)) return;

        ChatInput = "";
        gate.InjectUserNote(note);

        if (_activeStreamingTurn != null)
        {
            _activeStreamingTurn.TeamSteps.Add(new TeamPipelineStep
            {
                Title = "💬 User Injected Note for Orchestrator",
                Detail = note,
                State = TeamStepState.Completed
            });
            ScrollChatToBottom?.Invoke();
        }
    }

    private void StartSettingsHotReloadWatcher()
    {
        try
        {
            string settingsPath = _settingsService.SettingsFilePath;
            string? dir = Path.GetDirectoryName(settingsPath);
            string fileName = Path.GetFileName(settingsPath);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(fileName)) return;

            Directory.CreateDirectory(dir);
            _settingsWatcher = new FileSystemWatcher(dir, fileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                EnableRaisingEvents = true
            };

            void OnExternalChange(object? s, FileSystemEventArgs e)
            {
                if ((DateTimeOffset.UtcNow - _settingsService.LastLocalSaveUtc).TotalMilliseconds < 850)
                {
                    return;
                }

                _settingsReloadDebounceCts?.Cancel();
                var cts = new CancellationTokenSource();
                _settingsReloadDebounceCts = cts;

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(250, cts.Token).ConfigureAwait(false);
                        if (cts.Token.IsCancellationRequested) return;
                        if ((DateTimeOffset.UtcNow - _settingsService.LastLocalSaveUtc).TotalMilliseconds < 850) return;

                        var reloaded = _settingsService.Load();
                        await Dispatcher.UIThread.InvokeAsync(async () =>
                        {
                            _settings = reloaded;
                            OnPropertyChanged(nameof(Settings));
                            OnPropertyChanged(nameof(OllamaHeaderSummary));
                            OnPropertyChanged(nameof(OllamaEndpointShort));
                            OnPropertyChanged(nameof(OllamaStatusBarText));
                            OnPropertyChanged(nameof(AgentPipelineMode));
                            OnPropertyChanged(nameof(AgentPipelineModeLabel));
                            OnPropertyChanged(nameof(AgentPipelineModeTooltip));
                            OnPropertyChanged(nameof(AgentPipelineModePillBg));
                            OnPropertyChanged(nameof(HasRecentFiles));
                            NotifyThermalIndicatorProperties();
                            await PushEditorSettingsAsync();
                            await CheckOllamaStatusAsync();
                        });
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch
                    {
                    }
                });
            }

            _settingsWatcher.Changed += OnExternalChange;
            _settingsWatcher.Created += OnExternalChange;
            _settingsWatcher.Renamed += (s, e) => OnExternalChange(s, e);
        }
        catch
        {
            // Ignore watcher errors on restricted filesystems
        }
    }

    public async Task RunStartupUpdateCheckIfDueAsync()
    {
        var nowUtc = DateTimeOffset.UtcNow;
        if (!UpdateService.IsStartupCheckDue(_settings, nowUtc))
        {
            return;
        }

        // Let main window layout, Monaco initialization, and startup files render with zero contention
        await Task.Delay(1200).ConfigureAwait(false);

        var result = await _updateService.CheckForUpdatesAsync().ConfigureAwait(false);
        if (!result.ReachedServer)
        {
            // Silent no-op when offline
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            UpdateService.RecordCompletedCheck(_settings, DateTimeOffset.UtcNow);
            _ = Task.Run(() => _settingsService.Save(_settings));

            if (result.IsUpdateAvailable && result.Release != null && ShowUpdateDialog != null)
            {
                bool installerLaunched = await ShowUpdateDialog(result.Release, HasUnsavedTabs);
                if (installerLaunched)
                {
                    RequestGracefulShutdown?.Invoke();
                }
            }
        });
    }

    private async Task ClearChatInteractiveAsync()
    {
        if (ChatTurns.Count == 0) return;

        if (_settings.ConfirmClearChat && ConfirmClearChatDialog != null)
        {
            var (confirmed, dontAskAgain) = await ConfirmClearChatDialog();
            if (!confirmed) return;

            if (dontAskAgain)
            {
                _settings.ConfirmClearChat = false;
                await Task.Run(() => _settingsService.Save(_settings));
            }
        }

        foreach (var tab in Tabs)
        {
            if (tab.PendingHunkCount > 0)
            {
                tab.PendingHunkCount = 0;
                tab.ActiveTurnId = null;
                _ = SendToEditorAsync(new
                {
                    type = "acceptWholeTurn",
                    tabId = tab.Id,
                    turnId = ""
                });
            }
        }

        ChatTurns.Clear();
        NotifyActiveTabComputedProperties();
    }

    private sealed record AgentTurnBackgroundResult(
        bool ReachedServer,
        bool Canceled,
        string? ErrorMessage,
        string FinalDisplayMessage,
        bool HasCodeEdits,
        string ProposedContent,
        List<DiffHunk> Hunks,
        string? PreSerializedEditorPayload);

    private async Task SendPromptAsync()
    {
        string promptText = ChatInput.Trim();
        if (string.IsNullOrEmpty(promptText) || IsGenerating) return;

        ChatInput = "";
        var targetTab = _activeTab;
        string? targetTabId = targetTab?.Id;
        string targetTabTitle = targetTab?.Title ?? "";
        string targetLanguage = targetTab?.Language ?? "html";
        bool applyEdits = _isAgentEditMode && targetTab != null;
        string rawBefore = targetTab?.Content ?? "";

        var turn = new ChatTurn
        {
            UserPrompt = promptText,
            TargetTabId = targetTabId,
            TargetTabTitle = targetTabTitle,
            AssistantMessage = "Thinking...",
            IsStreaming = true
        };

        ChatTurns.Add(turn);
        ScrollChatToBottom?.Invoke();

        IsGenerating = true;
        _activeStreamingTurn = turn;
        var teamGate = new TeamPipelineControlGate();
        _activeTeamGate = teamGate;
        IsTeamPauseQueued = false;

        var cts = new CancellationTokenSource();
        _generationCts = cts;
        var ct = cts.Token;

        string baseUrl = _settings.Ollama.BaseUrl;
        string modelName = _settings.Ollama.ModelName;
        double temperature = _settings.Ollama.Temperature;
        int contextWindow = _settings.Ollama.ContextWindow;
        string keepAlive = _settings.Ollama.KeepAlive;
        AppSettings settingsSnapshot = _settings.Clone();
        string turnId = turn.Id;

        // Offload 100% of HTTP streaming, JSON line parsing, regex patching, and DiffPlex diffing
        // onto a background worker thread so the UI thread never blocks for even a single frame.
        AgentTurnBackgroundResult bgResult = await Task.Run(async () =>
        {
            string snapshotBefore = DiffAndPatchService.NormalizeLineEndings(rawBefore);
            var docVault = Base64AssetVault.VirtualizeDocument(snapshotBefore);
            string stubbedBefore = docVault.StubbedText;
            string assetLegend = docVault.BuildSystemPromptLegend();

            // Check whether Scoped Team Pipeline should engage for this file & model
            if (applyEdits && targetTabId != null)
            {
                var modelProfile = await _ollamaClient.GetModelProfileAsync(baseUrl, modelName, ct).ConfigureAwait(false);
                var structureMap = _structureService.Analyze(stubbedBefore, targetLanguage, targetTabTitle);

                if (ScopedTeamAgentService.ShouldEngageTeamPipeline(
                    settingsSnapshot.AgentPipelineMode,
                    applyEdits,
                    modelProfile,
                    structureMap))
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        turn.IsTeamPipeline = true;
                        IsTeamRunActive = true;
                    });

                    var uiBridge = new TurnScopedTeamUiBridge(this, turn);
                    try
                    {
                        var teamResult = await _scopedTeamService.RunPipelineAsync(
                            settingsSnapshot,
                            modelProfile,
                            targetTabTitle,
                            targetLanguage,
                            structureMap,
                            promptText,
                            teamGate,
                            uiBridge,
                            ct,
                            extraSystemContext: assetLegend).ConfigureAwait(false);

                        string cleanTeamSummary = docVault.PrettifyAssistantExplanation(teamResult.FinalSummaryMessage);

                        if (teamResult.HasCodeEdits && teamResult.ProposedFullContent != stubbedBefore)
                        {
                            string restoredTeamContent = await FinalizeProposedStubbedDocumentAsync(
                                docVault,
                                teamResult.ProposedFullContent,
                                targetTab,
                                targetLanguage).ConfigureAwait(false);

                            var teamHunks = _diffService.ComputeHunks(turnId, snapshotBefore, restoredTeamContent);
                            if (teamHunks.Count > 0)
                            {
                                string editorJson = JsonSerializer.Serialize(new
                                {
                                    type = "applyAgentTurn",
                                    tabId = targetTabId,
                                    turnId = turnId,
                                    snapshotBefore = snapshotBefore,
                                    newContent = restoredTeamContent,
                                    hunks = teamHunks
                                });

                                return new AgentTurnBackgroundResult(
                                    ReachedServer: teamResult.ReachedServer,
                                    Canceled: false,
                                    ErrorMessage: null,
                                    FinalDisplayMessage: cleanTeamSummary,
                                    HasCodeEdits: true,
                                    ProposedContent: restoredTeamContent,
                                    Hunks: teamHunks,
                                    PreSerializedEditorPayload: editorJson);
                            }
                        }

                        return new AgentTurnBackgroundResult(
                            ReachedServer: teamResult.ReachedServer,
                            Canceled: false,
                            ErrorMessage: null,
                            FinalDisplayMessage: cleanTeamSummary,
                            HasCodeEdits: false,
                            ProposedContent: snapshotBefore,
                            Hunks: new List<DiffHunk>(),
                            PreSerializedEditorPayload: null);
                    }
                    catch (OperationCanceledException)
                    {
                        uiBridge.SetInterTurnGateStatus("", false, false);
                        return new AgentTurnBackgroundResult(
                            ReachedServer: true,
                            Canceled: true,
                            ErrorMessage: null,
                            FinalDisplayMessage: "[Scoped Team Pipeline stopped]",
                            HasCodeEdits: false,
                            ProposedContent: snapshotBefore,
                            Hunks: new List<DiffHunk>(),
                            PreSerializedEditorPayload: null);
                    }
                    catch (Exception ex)
                    {
                        uiBridge.SetInterTurnGateStatus("", false, false);
                        return new AgentTurnBackgroundResult(
                            ReachedServer: false,
                            Canceled: false,
                            ErrorMessage: $"Connection error reaching {baseUrl} ({modelName}):\n{ex.Message}",
                            FinalDisplayMessage: "",
                            HasCodeEdits: false,
                            ProposedContent: snapshotBefore,
                            Hunks: new List<DiffHunk>(),
                            PreSerializedEditorPayload: null);
                    }
                }
            }

            string systemInstruction = BuildSystemPrompt(targetTabTitle, targetLanguage, applyEdits, assetLegend);
            string fullPrompt = BuildContextualUserPrompt(targetTabTitle, targetLanguage, stubbedBefore, promptText, targetTab != null);

            var rawBuilder = new StringBuilder(4096);
            string latestUiMessage = "Thinking...";
            int uiPostPending = 0;
            bool reachedServer = false;
            int receivedFirstToken = 0;

            void PostCoalescedStatus(string statusText, bool markOnline = false)
            {
                Volatile.Write(ref latestUiMessage, statusText);
                if (Interlocked.CompareExchange(ref uiPostPending, 1, 0) == 0)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        Interlocked.Exchange(ref uiPostPending, 0);
                        if (markOnline && !IsOllamaOnline)
                        {
                            IsOllamaOnline = true;
                        }
                        if (turn.IsStreaming)
                        {
                            turn.AssistantMessage = Volatile.Read(ref latestUiMessage);
                            ScrollChatToBottom?.Invoke();
                        }
                    }, DispatcherPriority.Background);
                }
            }

            // Heartbeat timer while Ollama evaluates the prompt or loads model weights into VRAM
            int waitingForAgentOnline = 0;
            using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var elapsedSw = Stopwatch.StartNew();
            var heartbeatTask = Task.Run(async () =>
            {
                try
                {
                    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
                    while (await timer.WaitForNextTickAsync(heartbeatCts.Token).ConfigureAwait(false))
                    {
                        if (Volatile.Read(ref receivedFirstToken) != 0) break;
                        if (Volatile.Read(ref waitingForAgentOnline) != 0)
                        {
                            PostCoalescedStatus(ModelWarmupCoordinator.WaitingForAgentMessage);
                        }
                        else
                        {
                            int secs = Math.Max(1, (int)elapsedSw.Elapsed.TotalSeconds);
                            PostCoalescedStatus($"Thinking... ({secs}s)");
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
            });

            var uiThrottleSw = Stopwatch.StartNew();
            int patchStartOffset = -1;
            string summaryPrefix = "";
            int streamedNewlines = 0;

            try
            {
                await foreach (string token in _ollamaClient.StreamGenerateAsync(
                    baseUrl,
                    modelName,
                    fullPrompt,
                    systemInstruction,
                    temperature,
                    contextWindow,
                    jsonFormat: false,
                    keepAlive: keepAlive,
                    ct: ct,
                    onWaitingForAgent: status =>
                    {
                        Volatile.Write(ref waitingForAgentOnline, 1);
                        PostCoalescedStatus(status);
                    }).ConfigureAwait(false))
                {
                    if (Interlocked.Exchange(ref receivedFirstToken, 1) == 0)
                    {
                        heartbeatCts.Cancel();
                    }

                    reachedServer = true;
                    rawBuilder.Append(token);

                    for (int i = 0; i < token.Length; i++)
                    {
                        if (token[i] == '\n') streamedNewlines++;
                    }

                    // Throttle UI updates to ~11 Hz max so Avalonia layout stays completely idle
                    if (uiThrottleSw.ElapsedMilliseconds >= 90)
                    {
                        uiThrottleSw.Restart();
                        string snapshot = rawBuilder.ToString();

                        if (applyEdits)
                        {
                            if (patchStartOffset < 0)
                            {
                                int srIdx = snapshot.IndexOf("<<<<<<< SEARCH", StringComparison.Ordinal);
                                int fenceIdx = snapshot.IndexOf("```", StringComparison.Ordinal);
                                int detectedIdx = (srIdx >= 0 && fenceIdx >= 0)
                                    ? Math.Min(srIdx, fenceIdx)
                                    : Math.Max(srIdx, fenceIdx);

                                if (detectedIdx >= 0)
                                {
                                    patchStartOffset = detectedIdx;
                                    summaryPrefix = snapshot[..detectedIdx].Trim();
                                }
                            }

                            if (patchStartOffset >= 0)
                            {
                                string progressMsg = string.IsNullOrEmpty(summaryPrefix)
                                    ? $"Generating inline edits... ({Math.Max(1, streamedNewlines)} lines)"
                                    : $"{summaryPrefix}\n\n[Generating inline edits... ({Math.Max(1, streamedNewlines)} lines)]";
                                PostCoalescedStatus(progressMsg, markOnline: true);
                            }
                            else
                            {
                                PostCoalescedStatus(snapshot, markOnline: true);
                            }
                        }
                        else
                        {
                            PostCoalescedStatus(snapshot, markOnline: true);
                        }
                    }
                }

                heartbeatCts.Cancel();
                string finalRaw = rawBuilder.ToString();

                if (applyEdits &&
                    targetTabId != null &&
                    _diffService.TryExtractProposedContent(
                        stubbedBefore,
                        finalRaw,
                        editModeEnabled: true,
                        out string proposedStubbed,
                        out string cleanExplanation))
                {
                    string prettyExplanation = docVault.PrettifyAssistantExplanation(cleanExplanation);
                    string restoredContent = await FinalizeProposedStubbedDocumentAsync(
                        docVault,
                        proposedStubbed,
                        targetTab,
                        targetLanguage).ConfigureAwait(false);

                    var hunks = _diffService.ComputeHunks(turnId, snapshotBefore, restoredContent);
                    if (hunks.Count > 0)
                    {
                        string editorJson = JsonSerializer.Serialize(new
                        {
                            type = "applyAgentTurn",
                            tabId = targetTabId,
                            turnId = turnId,
                            snapshotBefore = snapshotBefore,
                            newContent = restoredContent,
                            hunks = hunks
                        });

                        return new AgentTurnBackgroundResult(
                            ReachedServer: true,
                            Canceled: false,
                            ErrorMessage: null,
                            FinalDisplayMessage: prettyExplanation,
                            HasCodeEdits: true,
                            ProposedContent: restoredContent,
                            Hunks: hunks,
                            PreSerializedEditorPayload: editorJson);
                    }

                    return new AgentTurnBackgroundResult(
                        ReachedServer: true,
                        Canceled: false,
                        ErrorMessage: null,
                        FinalDisplayMessage: prettyExplanation,
                        HasCodeEdits: false,
                        ProposedContent: snapshotBefore,
                        Hunks: new List<DiffHunk>(),
                        PreSerializedEditorPayload: null);
                }

                string display = string.IsNullOrWhiteSpace(finalRaw)
                    ? "(No response returned from model.)"
                    : docVault.PrettifyAssistantExplanation(finalRaw.Trim());

                return new AgentTurnBackgroundResult(
                    ReachedServer: reachedServer,
                    Canceled: false,
                    ErrorMessage: null,
                    FinalDisplayMessage: display,
                    HasCodeEdits: false,
                    ProposedContent: snapshotBefore,
                    Hunks: new List<DiffHunk>(),
                    PreSerializedEditorPayload: null);
            }
            catch (OperationCanceledException)
            {
                heartbeatCts.Cancel();
                string partial = rawBuilder.Length > 0
                    ? rawBuilder.ToString().Trim() + "\n\n[Generation stopped]"
                    : "[Generation stopped]";

                return new AgentTurnBackgroundResult(
                    ReachedServer: reachedServer,
                    Canceled: true,
                    ErrorMessage: null,
                    FinalDisplayMessage: partial,
                    HasCodeEdits: false,
                    ProposedContent: snapshotBefore,
                    Hunks: new List<DiffHunk>(),
                    PreSerializedEditorPayload: null);
            }
            catch (Exception ex)
            {
                heartbeatCts.Cancel();
                return new AgentTurnBackgroundResult(
                    ReachedServer: false,
                    Canceled: false,
                    ErrorMessage: $"Connection error reaching {baseUrl} ({modelName}):\n{ex.Message}",
                    FinalDisplayMessage: "",
                    HasCodeEdits: false,
                    ProposedContent: snapshotBefore,
                    Hunks: new List<DiffHunk>(),
                    PreSerializedEditorPayload: null);
            }
            finally
            {
                try { await heartbeatTask.ConfigureAwait(false); } catch { }
            }
        });

        // Fast, non-blocking final state commit on UI thread
        turn.SnapshotBefore = DiffAndPatchService.NormalizeLineEndings(rawBefore);
        turn.InterTurnBanner = "";
        turn.IsPausedBetweenTurns = false;
        turn.IsThermalCooling = false;
        turn.IsStreaming = false;
        IsTeamRunActive = false;
        IsTeamPauseQueued = false;
        _activeTeamGate = null;
        _activeStreamingTurn = null;
        IsGenerating = false;
        cts.Dispose();
        if (_generationCts == cts) _generationCts = null;

        if (bgResult.ErrorMessage != null)
        {
            IsOllamaOnline = false;
            turn.AssistantMessage = bgResult.ErrorMessage;
        }
        else
        {
            if (bgResult.ReachedServer) IsOllamaOnline = true;
            turn.AssistantMessage = bgResult.FinalDisplayMessage;

            if (bgResult.HasCodeEdits && targetTab != null && bgResult.PreSerializedEditorPayload != null)
            {
                foreach (var prevTurn in ChatTurns)
                {
                    if (prevTurn != turn && prevTurn.TargetTabId == targetTab.Id && prevTurn.PendingHunkCount > 0)
                    {
                        prevTurn.PendingHunkCount = 0;
                    }
                }

                turn.SnapshotAfter = bgResult.ProposedContent;
                turn.Hunks = bgResult.Hunks;
                turn.TotalHunkCount = bgResult.Hunks.Count;
                turn.PendingHunkCount = bgResult.Hunks.Count;
                turn.HasEdits = true;

                targetTab.Content = bgResult.ProposedContent;
                targetTab.PendingHunkCount = bgResult.Hunks.Count;
                targetTab.ActiveTurnId = turn.Id;

                if (EditorSurface != null)
                {
                    await EditorSurface.PostJsonMessageAsync(bgResult.PreSerializedEditorPayload);
                }

                NotifyActiveTabComputedProperties();
                if (_isLivePreviewMode)
                {
                    await RefreshPreviewImmediateAsync();
                }
            }
        }

        ScrollChatToBottom?.Invoke();
    }

    private async Task<string> FinalizeProposedStubbedDocumentAsync(
        Base64AssetVault docVault,
        string proposedStubbed,
        DocumentTab? targetTab,
        string targetLanguage)
    {
        if (!docVault.HasAssets)
        {
            return docVault.RestoreToRealDocument(proposedStubbed, targetLanguage);
        }

        var duplicated = docVault.DetectDuplicatedAssets(proposedStubbed);
        var mode = DuplicateBase64ResolutionMode.InlineFullCopies;
        Dictionary<int, string>? externalLinks = null;
        HashSet<int>? dedupIndices = null;

        if (duplicated.Count > 0 && PromptDuplicateBase64ResolutionDialog != null)
        {
            mode = await Dispatcher.UIThread.InvokeAsync(() =>
                PromptDuplicateBase64ResolutionDialog(duplicated, targetLanguage)).ConfigureAwait(false);

            dedupIndices = duplicated.Select(d => d.Entry.Index).ToHashSet();

            if (mode == DuplicateBase64ResolutionMode.ExtractToExternalFile && PickSaveAssetFileDialog != null)
            {
                externalLinks = new Dictionary<int, string>();
                string? docDir = !string.IsNullOrWhiteSpace(targetTab?.FilePath)
                    ? Path.GetDirectoryName(targetTab!.FilePath)
                    : null;

                foreach (var notice in duplicated)
                {
                    string? savedAssetPath = await Dispatcher.UIThread.InvokeAsync(() =>
                        PickSaveAssetFileDialog(notice.Entry.SuggestedFileName, docDir)).ConfigureAwait(false);

                    if (!string.IsNullOrWhiteSpace(savedAssetPath))
                    {
                        try
                        {
                            string? assetParent = Path.GetDirectoryName(savedAssetPath);
                            if (!string.IsNullOrEmpty(assetParent))
                            {
                                Directory.CreateDirectory(assetParent);
                            }
                            await File.WriteAllBytesAsync(savedAssetPath, notice.Entry.DecodedBytes).ConfigureAwait(false);

                            string linkHref;
                            if (!string.IsNullOrEmpty(docDir))
                            {
                                linkHref = Path.GetRelativePath(docDir, savedAssetPath).Replace('\\', '/');
                            }
                            else
                            {
                                linkHref = Path.GetFileName(savedAssetPath);
                            }
                            externalLinks[notice.Entry.Index] = linkHref;
                        }
                        catch
                        {
                            // Fall back to keeping asset inline if disk write failed
                        }
                    }
                }

                // If user canceled every file save prompt, fall back to single-file deduplication so file size stays compact
                if (externalLinks.Count == 0)
                {
                    mode = DuplicateBase64ResolutionMode.DeduplicateInFile;
                }
            }
        }

        return docVault.RestoreToRealDocument(
            proposedStubbed,
            targetLanguage,
            mode,
            externalLinks,
            dedupIndices);
    }

    private static string BuildSystemPrompt(string title, string language, bool applyEdits, string assetLegend = "")
    {
        if (!applyEdits || string.IsNullOrEmpty(title))
        {
            return "You are a concise, helpful local coding assistant inside minK. Answer clearly and directly without fluff." +
                   (string.IsNullOrEmpty(assetLegend) ? "" : "\n" + assetLegend);
        }

        return $$"""
You are a precise local code editing agent inside minK.
The user is editing `{{title}}` (language: `{{language}}`).

RULES WHEN MAKING CODE EDITS:
1. First write a brief 1-3 sentence summary explaining what you changed.
2. When editing existing code, output targeted SEARCH/REPLACE blocks using this EXACT syntax:
<<<<<<< SEARCH
exact lines from the current file
=======
updated lines
>>>>>>> REPLACE

3. Include 1-3 unchanged surrounding lines in SEARCH so each block matches uniquely.
4. Only if the active file is completely empty or requires a 100% full-file rewrite, output the entire file inside a single ```{{language}} code block.
5. If the user is only asking a question and does NOT want code modified, answer concisely without any SEARCH/REPLACE blocks.{{assetLegend}}
""";
    }

    private static string BuildContextualUserPrompt(
        string title,
        string language,
        string snapshotBefore,
        string userRequest,
        bool hasActiveTab)
    {
        if (!hasActiveTab)
        {
            return userRequest;
        }

        return $$"""
Active Document (`{{title}}`, {{language}}):
```{{language}}
{{snapshotBefore}}
```

User Request:
{{userRequest}}
""";
    }

    private ChatTurn? GetLatestEditTurnForTab(DocumentTab? tab)
    {
        if (tab == null) return null;
        if (!string.IsNullOrEmpty(tab.ActiveTurnId))
        {
            var active = ChatTurns.LastOrDefault(t => t.Id == tab.ActiveTurnId);
            if (active != null) return active;
        }
        return ChatTurns.LastOrDefault(t => t.TargetTabId == tab.Id && t.HasEdits);
    }

    private void AcceptTurn(ChatTurn? turn)
    {
        if (turn == null || string.IsNullOrEmpty(turn.TargetTabId)) return;
        _ = SendToEditorAsync(new
        {
            type = "acceptWholeTurn",
            tabId = turn.TargetTabId,
            turnId = turn.Id
        });
    }

    private void CancelTurn(ChatTurn? turn)
    {
        if (turn == null || string.IsNullOrEmpty(turn.TargetTabId) || turn.IsReverted) return;
        _ = SendToEditorAsync(new
        {
            type = "cancelWholeTurn",
            tabId = turn.TargetTabId,
            turnId = turn.Id,
            snapshotBefore = turn.SnapshotBefore
        });
    }

    private void RestoreTurn(ChatTurn? turn)
    {
        if (turn == null || !turn.HasEdits || turn.IsStreaming || string.IsNullOrEmpty(turn.TargetTabId))
        {
            return;
        }

        var targetTab = Tabs.FirstOrDefault(t => t.Id == turn.TargetTabId);
        if (targetTab == null) return;

        if (_activeTab != targetTab)
        {
            ActiveTab = targetTab;
        }

        foreach (var other in ChatTurns)
        {
            if (other != turn && other.TargetTabId == targetTab.Id && other.PendingHunkCount > 0)
            {
                other.PendingHunkCount = 0;
            }
        }

        turn.IsReverted = false;
        turn.RevertedHunkCount = 0;
        turn.IsPartiallyModified = false;
        turn.TotalHunkCount = turn.Hunks.Count;
        turn.PendingHunkCount = turn.Hunks.Count;

        targetTab.Content = turn.SnapshotAfter;
        targetTab.PendingHunkCount = turn.Hunks.Count;
        targetTab.ActiveTurnId = turn.Id;

        _ = SendToEditorAsync(new
        {
            type = "applyAgentTurn",
            tabId = targetTab.Id,
            turnId = turn.Id,
            snapshotBefore = turn.SnapshotBefore,
            newContent = turn.SnapshotAfter,
            hunks = turn.Hunks
        });

        NotifyActiveTabComputedProperties();
        if (_isLivePreviewMode)
        {
            _ = RefreshPreviewImmediateAsync();
        }
    }

    private void AcceptActiveTabTurn()
    {
        if (_activeTab == null) return;
        var turn = ChatTurns.LastOrDefault(t => t.Id == _activeTab.ActiveTurnId)
                   ?? ChatTurns.LastOrDefault(t => t.TargetTabId == _activeTab.Id && t.HasEdits && !t.IsReverted);
        if (turn != null)
        {
            AcceptTurn(turn);
        }
        else
        {
            _ = SendToEditorAsync(new { type = "acceptWholeTurn", tabId = _activeTab.Id, turnId = "" });
        }
    }

    private void CancelActiveTabTurn()
    {
        if (_activeTab == null) return;
        var turn = ChatTurns.LastOrDefault(t => t.Id == _activeTab.ActiveTurnId)
                   ?? ChatTurns.LastOrDefault(t => t.TargetTabId == _activeTab.Id && t.HasEdits && !t.IsReverted);
        if (turn != null)
        {
            CancelTurn(turn);
        }
    }

    private void RestoreActiveTabTurn()
    {
        var turn = GetLatestEditTurnForTab(_activeTab);
        if (turn != null && turn.CanRestoreTurn)
        {
            RestoreTurn(turn);
        }
    }

    private sealed class TurnScopedTeamUiBridge : IScopedTeamUiCallbacks
    {
        private readonly MainViewModel _vm;
        private readonly ChatTurn _turn;

        public TurnScopedTeamUiBridge(MainViewModel vm, ChatTurn turn)
        {
            _vm = vm;
            _turn = turn;
        }

        public void SetPipelineHeader(string header)
        {
            Dispatcher.UIThread.Post(() =>
            {
                _turn.TeamPipelineHeader = header;
                _vm.ScrollChatToBottom?.Invoke();
            });
        }

        public string AddStep(string title, string detail, TeamStepState initialState = TeamStepState.Pending)
        {
            var step = new TeamPipelineStep
            {
                Title = title,
                Detail = detail,
                State = initialState
            };

            Dispatcher.UIThread.Post(() =>
            {
                _turn.TeamSteps.Add(step);
                _vm.ScrollChatToBottom?.Invoke();
            });
            return step.Id;
        }

        public void UpdateStep(string stepId, TeamStepState state, string? detail = null, string? newTitle = null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                var found = _turn.TeamSteps.FirstOrDefault(s => s.Id == stepId);
                if (found != null)
                {
                    found.State = state;
                    if (detail != null) found.Detail = detail;
                    if (!string.IsNullOrWhiteSpace(newTitle)) found.Title = newTitle;
                    _vm.ScrollChatToBottom?.Invoke();
                }
            });
        }

        public void SetAssistantProgress(string statusText, bool markServerOnline = true)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (markServerOnline && !_vm.IsOllamaOnline)
                {
                    _vm.IsOllamaOnline = true;
                }
                if (_turn.IsStreaming)
                {
                    _turn.AssistantMessage = statusText;
                    _vm.ScrollChatToBottom?.Invoke();
                }
            });
        }

        public void SetInterTurnGateStatus(string bannerText, bool isPaused, bool isThermalCooling)
        {
            Dispatcher.UIThread.Post(() =>
            {
                _turn.InterTurnBanner = bannerText;
                _turn.IsPausedBetweenTurns = isPaused;
                _turn.IsThermalCooling = isThermalCooling;
                _vm.ScrollChatToBottom?.Invoke();
            });
        }
    }
}
