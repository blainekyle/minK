using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using mink.Models;
using mink.Services;
using mink.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace mink.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _vm;
    private PreviewWindow? _detachedPreviewWindow;

    private double _lastExplorerWidth = 215;
    private double _lastChatWidth = 355;
    private int _scrollQueued;
    private bool _shutdownConfirmed;
    private bool _isWindowClosePromptOpen;

    private readonly ObservableCollection<object> _topNewTabMenuItems = new();
    private readonly ObservableCollection<object> _toolbarNewFileMenuItems = new();
    private readonly ObservableCollection<object> _recentFilesMenuItems = new();

    public MainWindow()
    {
        InitializeComponent();
        BindDynamicMenuFlyoutSources();

        DataContextChanged += OnDataContextChanged;
        Opened += OnWindowOpened;
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;
        SizeChanged += OnWindowSizeChanged;

        KeyDown += OnWindowKeyDown;
        AddHandler(DragDrop.DropEvent, OnFileDropped);
        ChatPromptBox.AddHandler(KeyDownEvent, OnChatPromptTunnelKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm != null)
        {
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm.Tabs.CollectionChanged -= OnTabsCollectionChanged;
        }

        _vm = DataContext as MainViewModel;
        if (_vm != null)
        {
            _vm.PropertyChanged += OnViewModelPropertyChanged;
            _vm.Tabs.CollectionChanged += OnTabsCollectionChanged;
            WireViewModelCallbacks(_vm);
            PopulateNewFileFlyoutItems(_topNewTabMenuItems);
            PopulateNewFileFlyoutItems(_toolbarNewFileMenuItems);
            PopulateRecentFilesFlyoutItems(_recentFilesMenuItems);
            UpdateWorkspaceColumnWidths();
            ScheduleTabStripLayoutSync(scrollActiveIntoView: true);
        }
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        if (_vm != null)
        {
            _vm.AttachEditorSurface(MonacoSurface);
            _vm.AttachDockedPreviewSurface(DockedPreviewSurfaceControl);
            _vm.StartLiveThermalPolling();
            UpdateWorkspaceColumnWidths();
            ScheduleTabStripLayoutSync(scrollActiveIntoView: true);
            _ = _vm.RunStartupUpdateCheckIfDueAsync();
        }
    }

    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        UpdateTopTabStripMaxWidthAndArrows();
    }

    private void OnTabsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ScheduleTabStripLayoutSync(scrollActiveIntoView: true);
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_shutdownConfirmed || _vm == null)
        {
            return;
        }

        var dirtyTabs = _vm.Tabs.Where(t => t.IsDirty).ToList();
        if (dirtyTabs.Count == 0)
        {
            return;
        }

        e.Cancel = true;
        if (_isWindowClosePromptOpen)
        {
            return;
        }

        _ = HandleWindowClosingWithDirtyTabsAsync(dirtyTabs);
    }

    private async Task HandleWindowClosingWithDirtyTabsAsync(List<DocumentTab> dirtyTabs)
    {
        if (_vm == null) return;
        _isWindowClosePromptOpen = true;
        try
        {
            var dlg = CloseActionWindow.ForMultipleDirtyTabsCloseApp(dirtyTabs.Select(t => t.Title).ToList());
            await dlg.ShowDialog<bool>(this);

            if (dlg.Decision == TabCloseUserDecision.Cancel)
            {
                return;
            }

            if (dlg.Decision == TabCloseUserDecision.SaveAndProceed)
            {
                foreach (var tab in dirtyTabs)
                {
                    if (_vm.Tabs.Contains(tab) && tab.IsDirty)
                    {
                        bool saved = await _vm.SaveSpecificTabAsync(tab);
                        if (!saved)
                        {
                            return; // Canceled Save As -> abort closing minK
                        }
                    }
                }
            }

            _shutdownConfirmed = true;
            _vm.RequestGracefulShutdown?.Invoke();
        }
        finally
        {
            _isWindowClosePromptOpen = false;
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _vm?.StopLiveThermalPolling();
        _vm?.DisposePreviewDirectoryWatcher();
        if (_detachedPreviewWindow != null)
        {
            _detachedPreviewWindow.Close();
            _detachedPreviewWindow = null;
        }
    }

    private void BindDynamicMenuFlyoutSources()
    {
        if (TopNewTabPlusButton.Flyout is MenuFlyout topNewFlyout)
        {
            topNewFlyout.ItemsSource = _topNewTabMenuItems;
        }
        if (NewFileMenuButton.Flyout is MenuFlyout toolbarNewFlyout)
        {
            toolbarNewFlyout.ItemsSource = _toolbarNewFileMenuItems;
        }
        if (RecentFilesMenuButton.Flyout is MenuFlyout recentFlyout)
        {
            recentFlyout.ItemsSource = _recentFilesMenuItems;
        }
    }

    private void OnNewFileFlyoutOpening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout flyout) return;
        var targetItems = ReferenceEquals(flyout, TopNewTabPlusButton.Flyout)
            ? _topNewTabMenuItems
            : _toolbarNewFileMenuItems;
        PopulateNewFileFlyoutItems(targetItems);
    }

    public void PopulateNewFileFlyoutItems(IList<object> targetItems)
    {
        targetItems.Clear();
        if (_vm == null) return;

        var ordered = _vm.GetOrderedNewFileTypes();
        const int primaryCount = 12;
        var primary = ordered.Take(primaryCount).ToList();
        var overflow = ordered.Skip(primaryCount).ToList();

        bool insertedUsedDivider = false;
        bool anyUsedInPrimary = primary.Any(p => p.UsageCount > 0);

        foreach (var spec in primary)
        {
            if (anyUsedInPrimary && !insertedUsedDivider && spec.UsageCount == 0)
            {
                targetItems.Add(new Separator());
                insertedUsedDivider = true;
            }
            targetItems.Add(CreateNewFileTypeMenuItem(spec));
        }

        if (overflow.Count > 0)
        {
            targetItems.Add(new Separator());
            var moreMenu = new MenuItem
            {
                Header = "More File Types",
                Icon = new TextBlock
                {
                    Text = "⋯",
                    FontSize = 13,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            foreach (var spec in overflow)
            {
                moreMenu.Items.Add(CreateNewFileTypeMenuItem(spec));
            }
            targetItems.Add(moreMenu);
        }
    }

    private MenuItem CreateNewFileTypeMenuItem(NewFileTypeOption spec)
    {
        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,18,Auto"),
            MinWidth = 185
        };

        headerGrid.Children.Add(new TextBlock
        {
            Text = spec.DisplayName,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        });

        var extBadge = new TextBlock
        {
            Text = spec.DefaultExtension,
            FontSize = 11,
            Foreground = SolidColorBrush.Parse("#8A94A6"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Grid.SetColumn(extBadge, 2);
        headerGrid.Children.Add(extBadge);

        var item = new MenuItem
        {
            Header = headerGrid,
            Icon = new TextBlock
            {
                Text = spec.Icon,
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        string key = spec.TypeKey;
        item.Click += (_, _) => _vm?.CreateNewTabOfTypeCommand.Execute(key);
        return item;
    }

    private void OnRecentFilesFlyoutOpening(object? sender, EventArgs e)
    {
        PopulateRecentFilesFlyoutItems(_recentFilesMenuItems);
    }

    public void PopulateRecentFilesFlyoutItems(IList<object> targetItems)
    {
        targetItems.Clear();
        if (_vm == null) return;

        var recents = _vm.GetRecentFileEntries();
        if (recents.Count == 0)
        {
            targetItems.Add(new MenuItem
            {
                Header = "No recent documents yet",
                IsEnabled = false
            });
            return;
        }

        foreach (var entry in recents)
        {
            var rowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,14,*"),
                MinWidth = 260
            };

            rowGrid.Children.Add(new TextBlock
            {
                Text = entry.FileName,
                FontSize = 12.5,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });

            var dirLabel = new TextBlock
            {
                Text = entry.DirectoryDisplay,
                FontSize = 11,
                Foreground = SolidColorBrush.Parse("#8A94A6"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 260
            };
            Grid.SetColumn(dirLabel, 2);
            rowGrid.Children.Add(dirLabel);

            var mi = new MenuItem
            {
                Header = rowGrid,
                Icon = new TextBlock
                {
                    Text = entry.Icon,
                    FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            ToolTip.SetTip(mi, entry.FullPath);

            string targetPath = entry.FullPath;
            mi.Click += (_, _) => _vm?.OpenRecentFileCommand.Execute(targetPath);
            targetItems.Add(mi);
        }

        targetItems.Add(new Separator());
        var clearItem = new MenuItem
        {
            Header = "Clear Recent Documents",
            Icon = new TextBlock
            {
                Text = "🗑",
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        clearItem.Click += (_, _) => _vm?.ClearRecentFilesCommand.Execute(null);
        targetItems.Add(clearItem);
    }

    private void WireViewModelCallbacks(MainViewModel vm)
    {
        vm.PickOpenFilesDialog = PickOpenFilesAsync;
        vm.PickSaveFileDialog = PickSaveFileAsync;
        vm.PickOpenFolderDialog = PickOpenFolderAsync;

        vm.ShowSettingsDialog = async (current, client) =>
        {
            var dlg = new SettingsWindow(current, client);
            await dlg.ShowDialog<bool>(this);
            return dlg.ResultSettings;
        };

        vm.ShowPreferencesDialog = async current =>
        {
            var dlg = new PreferencesWindow(
                current,
                vm.UpdateService,
                vm.HasUnsavedTabs,
                () => vm.RequestGracefulShutdown?.Invoke());
            await dlg.ShowDialog<bool>(this);
            return dlg.ResultSettings;
        };

        vm.ShowUpdateDialog = async (release, hasUnsaved) =>
        {
            var dlg = new UpdateWindow(release, vm.UpdateService, hasUnsaved);
            await dlg.ShowDialog<bool>(this);
            return dlg.InstallerLaunched;
        };

        vm.RequestGracefulShutdown = () =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                _shutdownConfirmed = true;
                if (_detachedPreviewWindow != null)
                {
                    _detachedPreviewWindow.Close();
                    _detachedPreviewWindow = null;
                }

                if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                {
                    desktop.Shutdown();
                }
                else
                {
                    Close();
                }
            });
        };

        vm.ConfirmClearChatDialog = async () =>
        {
            var dlg = new ConfirmClearWindow();
            await dlg.ShowDialog<bool>(this);
            return (dlg.Confirmed, dlg.DontAskAgain);
        };

        vm.ConfirmLastTabCloseAppDialog = async (isDirty, fileName) =>
        {
            var dlg = isDirty
                ? CloseActionWindow.ForDirtyLastTabCloseApp(fileName)
                : CloseActionWindow.ForCleanLastTabCloseApp();
            await dlg.ShowDialog<bool>(this);
            return dlg.Decision;
        };

        vm.ConfirmDirtyTabCloseDialog = async fileName =>
        {
            var dlg = CloseActionWindow.ForDirtySingleTabClose(fileName);
            await dlg.ShowDialog<bool>(this);
            return dlg.Decision;
        };

        vm.ConfirmCreateMissingLinkedFileDialog = async (displayRef, expectedPath) =>
        {
            var dlg = CloseActionWindow.ForMissingLinkedFile(displayRef, expectedPath);
            await dlg.ShowDialog<bool>(this);
            return dlg.Decision == TabCloseUserDecision.SaveAndProceed;
        };

        vm.PromptStartupChoiceOnDemoCloseDialog = async currentSettings =>
        {
            var dlg = new StartupChoiceWindow(currentSettings, openedFromPreferences: false);
            await dlg.ShowDialog<bool>(this);
            return dlg.Result;
        };

        vm.PromptDuplicateBase64ResolutionDialog = async (notices, docLang) =>
        {
            var dlg = new DuplicateBase64Window(notices, docLang);
            await dlg.ShowDialog<bool>(this);
            return dlg.SelectedMode;
        };

        vm.PickSaveAssetFileDialog = PickSaveAssetFileAsync;

        vm.RequestOpenDetachedPreviewWindow = () =>
        {
            if (_detachedPreviewWindow != null)
            {
                _detachedPreviewWindow.Activate();
                return;
            }

            var win = new PreviewWindow
            {
                DataContext = vm
            };

            win.WindowClosingWithAction += dockBack =>
            {
                _detachedPreviewWindow = null;
                vm.OnDetachedWindowClosed(dockBack);
            };

            _detachedPreviewWindow = win;
            vm.AttachDetachedPreviewSurface(win.PreviewSurface);
            win.Show();
        };

        vm.RequestCloseDetachedPreviewWindow = () =>
        {
            _detachedPreviewWindow?.Close();
        };

        vm.RequestOpenTabSearchFlyout = () =>
        {
            Dispatcher.UIThread.Post(() => TabSearchCaretButton.Flyout?.ShowAt(TabSearchCaretButton));
        };

        vm.ScrollChatToBottom = () =>
        {
            if (Interlocked.CompareExchange(ref _scrollQueued, 1, 0) == 0)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    Interlocked.Exchange(ref _scrollQueued, 0);
                    ChatScrollViewer.ScrollToEnd();
                }, DispatcherPriority.Background);
            }
        };
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsExplorerVisible) or
            nameof(MainViewModel.IsDockedPreviewVisible) or
            nameof(MainViewModel.IsChatVisible))
        {
            UpdateWorkspaceColumnWidths();
        }
        else if (e.PropertyName == nameof(MainViewModel.ActiveTab))
        {
            ScheduleTabStripLayoutSync(scrollActiveIntoView: true);
        }
    }

    // ==================== CHROME-STYLE TOP TAB STRIP, OVERFLOW ARROWS & TAB SEARCH ====================

    private Action? _topTabSearchEnterAction;

    private void ScheduleTabStripLayoutSync(bool scrollActiveIntoView)
    {
        Dispatcher.UIThread.Post(() =>
        {
            UpdateTopTabStripMaxWidthAndArrows();
            if (scrollActiveIntoView)
            {
                EnsureActiveTabVisibleInScrollViewer();
            }
            UpdateTopTabStripMaxWidthAndArrows();
        }, DispatcherPriority.Loaded);
    }

    private void UpdateTopTabStripMaxWidthAndArrows()
    {
        double winW = Bounds.Width > 100 ? Bounds.Width : Width;
        // Reserve: 146px Win32 caption buttons + ~136px (caret + arrows + '+' button + margins) + 84px open draggable title-bar gap
        double maxStripWidth = Math.Max(180, winW - 366);
        TabStripScrollViewer.MaxWidth = maxStripWidth;

        double extentW = TabStripScrollViewer.Extent.Width;
        double viewportW = TabStripScrollViewer.Viewport.Width;
        double offsetX = TabStripScrollViewer.Offset.X;

        bool overflows = extentW > viewportW + 1.5 && viewportW > 10;
        TabScrollLeftBtn.IsVisible = overflows;
        TabScrollRightBtn.IsVisible = overflows;

        if (overflows)
        {
            TabScrollLeftBtn.IsEnabled = offsetX > 0.5;
            TabScrollRightBtn.IsEnabled = offsetX < (extentW - viewportW - 0.5);
        }
    }

    private void EnsureActiveTabVisibleInScrollViewer()
    {
        if (_vm?.ActiveTab == null) return;
        int idx = _vm.Tabs.IndexOf(_vm.ActiveTab);
        if (idx < 0) return;

        if (TopTabListBox.ContainerFromIndex(idx) is Control itemContainer)
        {
            var pt = itemContainer.TranslatePoint(new Point(0, 0), TabStripScrollViewer);
            if (pt.HasValue)
            {
                double itemLeft = pt.Value.X;
                double itemRight = itemLeft + itemContainer.Bounds.Width;
                double viewW = TabStripScrollViewer.Viewport.Width;
                double curX = TabStripScrollViewer.Offset.X;

                if (itemLeft < 0)
                {
                    TabStripScrollViewer.Offset = new Vector(Math.Max(0, curX + itemLeft - 12), 0);
                }
                else if (viewW > 20 && itemRight > viewW)
                {
                    double maxOff = Math.Max(0, TabStripScrollViewer.Extent.Width - viewW);
                    TabStripScrollViewer.Offset = new Vector(Math.Min(maxOff, curX + (itemRight - viewW) + 12), 0);
                }
            }
        }
    }

    private void OnTabStripScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        UpdateTopTabStripMaxWidthAndArrows();
    }

    private void OnTabStripPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        double extentW = TabStripScrollViewer.Extent.Width;
        double viewportW = TabStripScrollViewer.Viewport.Width;
        if (extentW <= viewportW + 1) return;

        double delta = (Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? -e.Delta.X : -e.Delta.Y) * 95.0;
        double maxOff = Math.Max(0, extentW - viewportW);
        double nextX = Math.Clamp(TabStripScrollViewer.Offset.X + delta, 0, maxOff);
        TabStripScrollViewer.Offset = new Vector(nextX, 0);
        e.Handled = true;
    }

    private void OnTabScrollLeftClick(object? sender, RoutedEventArgs e)
    {
        double nextX = Math.Max(0, TabStripScrollViewer.Offset.X - 210);
        TabStripScrollViewer.Offset = new Vector(nextX, 0);
        UpdateTopTabStripMaxWidthAndArrows();
    }

    private void OnTabScrollRightClick(object? sender, RoutedEventArgs e)
    {
        double maxOff = Math.Max(0, TabStripScrollViewer.Extent.Width - TabStripScrollViewer.Viewport.Width);
        double nextX = Math.Min(maxOff, TabStripScrollViewer.Offset.X + 210);
        TabStripScrollViewer.Offset = new Vector(nextX, 0);
        UpdateTopTabStripMaxWidthAndArrows();
    }

    private void OnTabSearchFlyoutOpening(object? sender, EventArgs e)
    {
        TabSearchInputBox.Text = "";
        PopulateTabSearchResults("");
    }

    private void OnTabSearchFlyoutOpened(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() => TabSearchInputBox.Focus(), DispatcherPriority.Input);
    }

    private void OnTabSearchInputTextChanged(object? sender, TextChangedEventArgs e)
    {
        PopulateTabSearchResults(TabSearchInputBox.Text);
    }

    private void OnTabSearchInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _topTabSearchEnterAction != null)
        {
            e.Handled = true;
            var act = _topTabSearchEnterAction;
            act();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            TabSearchCaretButton.Flyout?.Hide();
        }
    }

    private void PopulateTabSearchResults(string? query)
    {
        TabSearchResultsPanel.Children.Clear();
        _topTabSearchEnterAction = null;
        if (_vm == null) return;

        var (openMatches, closedMatches) = _vm.QueryTabSwitcher(query);
        var nowUtc = DateTimeOffset.UtcNow;

        if (openMatches.Count == 0 && closedMatches.Count == 0)
        {
            TabSearchResultsPanel.Children.Add(new TextBlock
            {
                Text = "No matching tabs found.",
                FontSize = 12,
                Foreground = SolidColorBrush.Parse("#8A9099"),
                Margin = new Thickness(10, 10)
            });
            return;
        }

        if (openMatches.Count > 0)
        {
            TabSearchResultsPanel.Children.Add(new TextBlock
            {
                Text = "Open Tabs",
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = SolidColorBrush.Parse("#9AA0A6"),
                Margin = new Thickness(10, 4, 10, 4)
            });

            foreach (var tab in openMatches)
            {
                var captured = tab;
                bool isCurrent = ReferenceEquals(captured, _vm.ActiveTab);
                void ActivateAction()
                {
                    if (_vm != null) _vm.ActiveTab = captured;
                    TabSearchCaretButton.Flyout?.Hide();
                    ScheduleTabStripLayoutSync(scrollActiveIntoView: true);
                }

                _topTabSearchEnterAction ??= ActivateAction;
                TabSearchResultsPanel.Children.Add(CreateChromeSwitcherRow(
                    captured.FileIcon,
                    captured.DisplayTitle,
                    captured.SwitcherSubtitle,
                    isCurrent,
                    ActivateAction));
            }
        }

        if (closedMatches.Count > 0)
        {
            TabSearchResultsPanel.Children.Add(new Border
            {
                Height = 1,
                Background = SolidColorBrush.Parse("#30333A"),
                Margin = new Thickness(6, openMatches.Count > 0 ? 8 : 2, 6, 6),
                IsVisible = openMatches.Count > 0
            });

            TabSearchResultsPanel.Children.Add(new TextBlock
            {
                Text = "Recently Closed",
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = SolidColorBrush.Parse("#9AA0A6"),
                Margin = new Thickness(10, 2, 10, 4)
            });

            foreach (var rec in closedMatches)
            {
                var capturedRec = rec;
                void ReopenAction()
                {
                    _vm?.ReopenClosedTab(capturedRec);
                    TabSearchCaretButton.Flyout?.Hide();
                    ScheduleTabStripLayoutSync(scrollActiveIntoView: true);
                }

                _topTabSearchEnterAction ??= ReopenAction;
                TabSearchResultsPanel.Children.Add(CreateChromeSwitcherRow(
                    capturedRec.Icon,
                    capturedRec.Title,
                    capturedRec.FormatSubtitle(nowUtc),
                    isCurrentActive: false,
                    ReopenAction));
            }
        }
    }

    private static Button CreateChromeSwitcherRow(
        string iconText,
        string title,
        string subtitle,
        bool isCurrentActive,
        Action onClick)
    {
        var iconTile = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(7),
            Background = SolidColorBrush.Parse(isCurrentActive ? "#1B3B5A" : "#2C2F36"),
            BorderBrush = SolidColorBrush.Parse(isCurrentActive ? "#38BDF8" : "#3A3E47"),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = iconText,
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var textStack = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center
        };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = SolidColorBrush.Parse("#F1F3F4"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        textStack.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 11,
            Foreground = SolidColorBrush.Parse("#9AA0A6"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,10,*,Auto")
        };
        rowGrid.Children.Add(iconTile);
        Grid.SetColumn(textStack, 2);
        rowGrid.Children.Add(textStack);

        if (isCurrentActive)
        {
            var activePill = new Border
            {
                Background = SolidColorBrush.Parse("#153A5B"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Child = new TextBlock
                {
                    Text = "Active",
                    FontSize = 10,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = SolidColorBrush.Parse("#7DD3FC")
                }
            };
            Grid.SetColumn(activePill, 3);
            rowGrid.Children.Add(activePill);
        }

        var btn = new Button
        {
            Classes = { "toolbar-btn" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = SolidColorBrush.Parse(isCurrentActive ? "#282C34" : "Transparent"),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(8, 6),
            Content = rowGrid
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void UpdateWorkspaceColumnWidths()
    {
        if (_vm == null || WorkspaceGrid.ColumnDefinitions.Count < 6) return;

        var cols = WorkspaceGrid.ColumnDefinitions;

        if (!_vm.IsExplorerVisible && cols[0].Width.IsAbsolute && cols[0].Width.Value > 80)
        {
            _lastExplorerWidth = cols[0].Width.Value;
        }
        if (!_vm.IsChatVisible && cols[5].Width.IsAbsolute && cols[5].Width.Value > 180)
        {
            _lastChatWidth = cols[5].Width.Value;
        }

        cols[0].Width = _vm.IsExplorerVisible
            ? new GridLength(_lastExplorerWidth, GridUnitType.Pixel)
            : new GridLength(0, GridUnitType.Pixel);

        cols[1].Width = new GridLength(1, GridUnitType.Star);
        cols[1].MinWidth = 220;

        cols[2].Width = _vm.IsDockedPreviewVisible
            ? new GridLength(4, GridUnitType.Pixel)
            : new GridLength(0, GridUnitType.Pixel);

        cols[3].Width = _vm.IsDockedPreviewVisible
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0, GridUnitType.Pixel);
        cols[3].MinWidth = _vm.IsDockedPreviewVisible ? 180 : 0;

        cols[4].Width = _vm.IsChatVisible
            ? new GridLength(4, GridUnitType.Pixel)
            : new GridLength(0, GridUnitType.Pixel);

        cols[5].Width = _vm.IsChatVisible
            ? new GridLength(_lastChatWidth, GridUnitType.Pixel)
            : new GridLength(0, GridUnitType.Pixel);
        cols[5].MinWidth = _vm.IsChatVisible ? 240 : 0;
    }

    private void OnChatPromptTunnelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            e.Handled = true;
            if (_vm != null)
            {
                if (_vm.IsNotGenerating)
                {
                    _ = _vm.SendPromptCommand.ExecuteAsync(null);
                }
                else if (_vm.IsTeamRunActive)
                {
                    _vm.InjectNoteIntoActiveTeamRun();
                }
            }
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm == null) return;

        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (ctrl && shift && e.Key == Key.S)
        {
            e.Handled = true;
            _ = _vm.SaveFileAsCommand.ExecuteAsync(null);
        }
        else if (ctrl && shift && e.Key == Key.T)
        {
            e.Handled = true;
            _vm.ReopenLastClosedTabCommand.Execute(null);
        }
        else if (ctrl && shift && e.Key == Key.A)
        {
            e.Handled = true;
            TabSearchCaretButton.Flyout?.ShowAt(TabSearchCaretButton);
        }
        else if (ctrl && e.Key == Key.S)
        {
            e.Handled = true;
            _ = _vm.SaveFileCommand.ExecuteAsync(null);
        }
        else if (ctrl && e.Key == Key.O)
        {
            e.Handled = true;
            _ = _vm.OpenFileCommand.ExecuteAsync(null);
        }
        else if (ctrl && e.Key == Key.N)
        {
            e.Handled = true;
            _vm.NewFileCommand.Execute(null);
        }
        else if (ctrl && e.Key == Key.W)
        {
            e.Handled = true;
            if (_vm.ActiveTab != null)
            {
                _vm.CloseTabCommand.Execute(_vm.ActiveTab);
            }
        }
        else if (ctrl && e.Key == Key.B)
        {
            e.Handled = true;
            _vm.ToggleExplorerCommand.Execute(null);
        }
        else if (ctrl && e.Key == Key.OemComma)
        {
            e.Handled = true;
            _ = _vm.OpenPreferencesCommand.ExecuteAsync(null);
        }
    }

    private void OnFileDropped(object? sender, DragEventArgs e)
    {
        if (_vm == null) return;
        var files = e.Data.GetFiles();
        if (files == null) return;

        foreach (var item in files)
        {
            string? localPath = item.TryGetLocalPath();
            if (!string.IsNullOrEmpty(localPath))
            {
                if (File.Exists(localPath))
                {
                    _vm.OpenFileFromPath(localPath);
                }
                else if (Directory.Exists(localPath))
                {
                    _vm.LoadFolder(localPath);
                }
            }
        }
    }

    private async Task<string[]?> PickOpenFilesAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open File — minK",
            AllowMultiple = true,
            FileTypeFilter = new List<FilePickerFileType>
            {
                new("Web & Code Files")
                {
                    Patterns = new[] { "*.html", "*.htm", "*.css", "*.js", "*.mjs", "*.ts", "*.json", "*.py", "*.md", "*.svg", "*.xml", "*.yaml", "*.yml" }
                },
                new("HTML Files") { Patterns = new[] { "*.html", "*.htm" } },
                new("Python Files") { Patterns = new[] { "*.py" } },
                FilePickerFileTypes.All
            }
        });

        if (files == null || files.Count == 0) return null;

        return files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrEmpty(p))
            .Cast<string>()
            .ToArray();
    }

    private async Task<string?> PickSaveFileAsync(string suggestedFileName)
    {
        string rawExt = Path.GetExtension(suggestedFileName).TrimStart('.').ToLowerInvariant();
        string defaultExt = string.IsNullOrWhiteSpace(rawExt) ? "txt" : rawExt;

        var choices = new List<FilePickerFileType>();
        if (!string.IsNullOrWhiteSpace(rawExt))
        {
            choices.Add(new($"{rawExt.ToUpperInvariant()} File") { Patterns = new[] { $"*.{rawExt}" } });
        }
        choices.AddRange(new[]
        {
            new FilePickerFileType("HTML Document") { Patterns = new[] { "*.html", "*.htm" } },
            new FilePickerFileType("Markdown") { Patterns = new[] { "*.md" } },
            new FilePickerFileType("CSS Stylesheet") { Patterns = new[] { "*.css" } },
            new FilePickerFileType("JavaScript / TypeScript") { Patterns = new[] { "*.js", "*.ts" } },
            new FilePickerFileType("Python Script") { Patterns = new[] { "*.py" } },
            new FilePickerFileType("JSON") { Patterns = new[] { "*.json" } },
            FilePickerFileTypes.All
        });

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save File — minK",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = defaultExt,
            FileTypeChoices = choices
        });

        return file?.TryGetLocalPath();
    }

    private async Task<string?> PickSaveAssetFileAsync(string suggestedFileName, string? startFolder)
    {
        string rawExt = Path.GetExtension(suggestedFileName).TrimStart('.').ToLowerInvariant();
        string defaultExt = string.IsNullOrWhiteSpace(rawExt) ? "bin" : rawExt;

        IStorageFolder? suggestedStart = null;
        if (!string.IsNullOrWhiteSpace(startFolder) && Directory.Exists(startFolder))
        {
            try
            {
                suggestedStart = await StorageProvider.TryGetFolderFromPathAsync(startFolder);
            }
            catch
            {
            }
        }

        var choices = new List<FilePickerFileType>
        {
            new($"{defaultExt.ToUpperInvariant()} Asset") { Patterns = new[] { $"*.{defaultExt}" } },
            FilePickerFileTypes.All
        };

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Extract & Save Embedded Asset — minK",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = defaultExt,
            SuggestedStartLocation = suggestedStart,
            FileTypeChoices = choices
        });

        return file?.TryGetLocalPath();
    }

    private async Task<string?> PickOpenFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open Project Folder — minK",
            AllowMultiple = false
        });

        return folders?.FirstOrDefault()?.TryGetLocalPath();
    }
}
