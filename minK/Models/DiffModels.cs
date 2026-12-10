using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace mink.Models
{
    public class DiffHunk
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = "";

        [JsonPropertyName("turnId")]
        public string TurnId { get; set; } = "";

        [JsonPropertyName("newStartLine")]
        public int NewStartLine { get; set; }

        [JsonPropertyName("newLineCount")]
        public int NewLineCount { get; set; }

        [JsonPropertyName("anchorLine")]
        public int AnchorLine { get; set; }

        [JsonPropertyName("originalLines")]
        public string[] OriginalLines { get; set; } = Array.Empty<string>();

        [JsonPropertyName("modifiedLines")]
        public string[] ModifiedLines { get; set; } = Array.Empty<string>();

        [JsonPropertyName("hadTrailingNewline")]
        public bool HadTrailingNewline { get; set; } = true;
    }

    public enum TeamStepState
    {
        Pending,
        Running,
        Paused,
        Cooling,
        Completed,
        Skipped,
        Failed
    }

    public class TeamPipelineStep : ObservableObject
    {
        private string _title = "";
        private string _detail = "";
        private TeamStepState _state = TeamStepState.Pending;

        public string Id { get; init; } = Guid.NewGuid().ToString("N");

        public string Title
        {
            get => _title;
            set => SetProperty(ref _title, value);
        }

        public string Detail
        {
            get => _detail;
            set
            {
                if (SetProperty(ref _detail, value))
                {
                    OnPropertyChanged(nameof(HasDetail));
                }
            }
        }

        public bool HasDetail => !string.IsNullOrWhiteSpace(_detail);

        public TeamStepState State
        {
            get => _state;
            set
            {
                if (SetProperty(ref _state, value))
                {
                    OnPropertyChanged(nameof(StatusGlyph));
                    OnPropertyChanged(nameof(StatusBrush));
                    OnPropertyChanged(nameof(TitleBrush));
                }
            }
        }

        public string StatusGlyph => _state switch
        {
            TeamStepState.Running => "●",
            TeamStepState.Paused => "⏸",
            TeamStepState.Cooling => "🌡",
            TeamStepState.Completed => "✓",
            TeamStepState.Skipped => "–",
            TeamStepState.Failed => "✕",
            _ => "○"
        };

        public IBrush StatusBrush => _state switch
        {
            TeamStepState.Running => SolidColorBrush.Parse("#56D4FF"),
            TeamStepState.Paused => SolidColorBrush.Parse("#FBBF24"),
            TeamStepState.Cooling => SolidColorBrush.Parse("#F97316"),
            TeamStepState.Completed => SolidColorBrush.Parse("#3FB950"),
            TeamStepState.Failed => SolidColorBrush.Parse("#F85149"),
            _ => SolidColorBrush.Parse("#767676")
        };

        public IBrush TitleBrush => _state switch
        {
            TeamStepState.Running => SolidColorBrush.Parse("#FFFFFF"),
            TeamStepState.Completed => SolidColorBrush.Parse("#D4D4D4"),
            TeamStepState.Paused or TeamStepState.Cooling => SolidColorBrush.Parse("#FDE68A"),
            TeamStepState.Failed => SolidColorBrush.Parse("#FFA198"),
            _ => SolidColorBrush.Parse("#8E8E93")
        };
    }

    public class ChatTurn : ObservableObject
    {
        private string _assistantMessage = "";
        private bool _isStreaming;
        private bool _hasEdits;
        private bool _isReverted;
        private bool _isPartiallyModified;
        private int _pendingHunkCount;
        private int _totalHunkCount;
        private int _revertedHunkCount;
        private bool _isTeamPipeline;
        private string _teamPipelineHeader = "";
        private string _interTurnBanner = "";
        private bool _isThermalCooling;
        private bool _isPausedBetweenTurns;

        public string Id { get; } = Guid.NewGuid().ToString("N");
        public DateTime CreatedAt { get; } = DateTime.Now;
        public string TimeDisplay => CreatedAt.ToString("h:mm tt");

        public string UserPrompt { get; set; } = "";
        public string? TargetTabId { get; set; }
        public string TargetTabTitle { get; set; } = "";
        public string SnapshotBefore { get; set; } = "";
        public string SnapshotAfter { get; set; } = "";
        public List<DiffHunk> Hunks { get; set; } = new();
        public ObservableCollection<TeamPipelineStep> TeamSteps { get; } = new();

        public bool IsTeamPipeline
        {
            get => _isTeamPipeline;
            set => SetProperty(ref _isTeamPipeline, value);
        }

        public string TeamPipelineHeader
        {
            get => _teamPipelineHeader;
            set => SetProperty(ref _teamPipelineHeader, value);
        }

        public string InterTurnBanner
        {
            get => _interTurnBanner;
            set
            {
                if (SetProperty(ref _interTurnBanner, value))
                {
                    OnPropertyChanged(nameof(HasInterTurnBanner));
                }
            }
        }

        public bool HasInterTurnBanner => !string.IsNullOrWhiteSpace(_interTurnBanner);

        public bool IsThermalCooling
        {
            get => _isThermalCooling;
            set => SetProperty(ref _isThermalCooling, value);
        }

        public bool IsPausedBetweenTurns
        {
            get => _isPausedBetweenTurns;
            set => SetProperty(ref _isPausedBetweenTurns, value);
        }

        public string AssistantMessage
        {
            get => _assistantMessage;
            set => SetProperty(ref _assistantMessage, value);
        }

        public bool IsStreaming
        {
            get => _isStreaming;
            set
            {
                if (SetProperty(ref _isStreaming, value))
                {
                    NotifyActionStates();
                }
            }
        }

        public bool HasEdits
        {
            get => _hasEdits;
            set
            {
                if (SetProperty(ref _hasEdits, value))
                {
                    NotifyActionStates();
                }
            }
        }

        public bool IsReverted
        {
            get => _isReverted;
            set
            {
                if (SetProperty(ref _isReverted, value))
                {
                    NotifyActionStates();
                }
            }
        }

        public bool IsPartiallyModified
        {
            get => _isPartiallyModified;
            set
            {
                if (SetProperty(ref _isPartiallyModified, value))
                {
                    NotifyActionStates();
                }
            }
        }

        public int TotalHunkCount
        {
            get => _totalHunkCount;
            set
            {
                if (SetProperty(ref _totalHunkCount, value))
                {
                    NotifyActionStates();
                }
            }
        }

        public int PendingHunkCount
        {
            get => _pendingHunkCount;
            set
            {
                if (SetProperty(ref _pendingHunkCount, value))
                {
                    NotifyActionStates();
                }
            }
        }

        public int RevertedHunkCount
        {
            get => _revertedHunkCount;
            set
            {
                if (SetProperty(ref _revertedHunkCount, value))
                {
                    NotifyActionStates();
                }
            }
        }

        public bool CanAcceptAll => _hasEdits && !_isReverted && !_isStreaming && _pendingHunkCount > 0;
        public bool CanRevertTurn => _hasEdits && !_isReverted && !_isStreaming;
        public bool CanRestoreTurn => _hasEdits && !_isStreaming && (_isReverted || _revertedHunkCount > 0 || _isPartiallyModified);

        public IBrush EditStatusBrush => _isReverted
            ? SolidColorBrush.Parse("#E3B341")
            : SolidColorBrush.Parse("#7EE787");

        public string EditStatusBadge
        {
            get
            {
                if (!_hasEdits) return "";
                if (_isReverted) return "⟲ Turn Canceled";
                if (_revertedHunkCount > 0 && _pendingHunkCount > 0)
                    return $"● {_pendingHunkCount} pending, {_revertedHunkCount} reverted in {TargetTabTitle}";
                if (_revertedHunkCount > 0 && _pendingHunkCount == 0)
                    return $"● Partial edits kept ({_revertedHunkCount} reverted) in {TargetTabTitle}";
                if (_pendingHunkCount > 0)
                    return $"● {_pendingHunkCount} of {_totalHunkCount} edit(s) pending in {TargetTabTitle}";
                if (_isPartiallyModified)
                    return $"● Modified since turn in {TargetTabTitle}";
                return $"✓ Edits applied to {TargetTabTitle}";
            }
        }

        private void NotifyActionStates()
        {
            OnPropertyChanged(nameof(CanAcceptAll));
            OnPropertyChanged(nameof(CanRevertTurn));
            OnPropertyChanged(nameof(CanRestoreTurn));
            OnPropertyChanged(nameof(EditStatusBadge));
            OnPropertyChanged(nameof(EditStatusBrush));
        }
    }

    public class ExplorerFileItem
    {
        public string Name { get; set; } = "";
        public string FullPath { get; set; } = "";
        public string Icon { get; set; } = "📄";
    }
}
