// SPDX-License-Identifier: BSD-3-Clause

using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RadiusXtract.Helpers;
using RadiusXtract.Models;
using RadiusXtract.ViewModels;
using RadiusXtract.Views;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.System;
using Windows.UI.Core;

namespace RadiusXtract;

public sealed partial class MainWindow : Window
{
    private readonly AppShellViewModel ViewModel;
    private sealed record ConsoleLogEntry(string Timestamp, string Message, string ColorHex);
    private sealed record NavEntry(int TabIndex, HomeWorkspaceSnapshot? HomeSnapshot, List<ConsoleLogEntry>? EstimateConsoleSnapshot = null);
    private const int MaxNavHistoryEntries = 10;
    private readonly List<NavEntry> _backStack = new();
    private readonly List<NavEntry> _forwardStack = new();
    private readonly Dictionary<int, List<ConsoleLogEntry>> _consoleHistoryByTab = new()
    {
        [0] = new List<ConsoleLogEntry>(),
        [4] = new List<ConsoleLogEntry>(),
    };
    private double _pointerX;
    private double _pointerY;
    private bool _isDraggingConsole;

    private const double MinConsoleWidth = 340;
    private const double MinConsoleHeight = 150;
    private ResizeDirection _resizeDirection = ResizeDirection.None;
    private double _resizeStartPointerX;
    private double _resizeStartPointerY;
    private double _resizeStartLeft;
    private double _resizeStartTop;
    private double _resizeStartWidth;
    private double _resizeStartHeight;

    public MainWindow()
    {
        this.InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        ViewModel = new AppShellViewModel();
        
        // Initial setup: Multi-pipe Segregation (SplitPage) is the default Home landing view
        ApplyTabSelection(4);
        UpdateNavHistoryButtons();
        
        // Subscribe to view model events
        ViewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(ViewModel.StatusText))
                StatusLabel.Text = ViewModel.StatusText;
            if (e.PropertyName == nameof(ViewModel.StatusDotColor))
                StatusDot.Fill = UiThemeHelpers.GetBrush(ViewModel.StatusDotColor);
            if (e.PropertyName == nameof(ViewModel.PointCountLabel))
                PointCountLabel.Text = ViewModel.PointCountLabel;
            if (e.PropertyName == nameof(ViewModel.ActiveFileName))
                ActiveFileText.Text = "- " + ViewModel.ActiveFileName;
            if (e.PropertyName == nameof(ViewModel.UnitLabel))
                UnitLabel.Text = ViewModel.UnitLabel;
            if (e.PropertyName == nameof(ViewModel.IsConsoleOpen))
                ConsoleCanvas.Visibility = ViewModel.IsConsoleOpen ? Visibility.Visible : Visibility.Collapsed;
        };

        // Hook up estimate page events
        PageEstimate.ViewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(PageEstimate.ViewModel.EstimateState) ||
                e.PropertyName == nameof(PageEstimate.ViewModel.TotalPoints) ||
                e.PropertyName == nameof(PageEstimate.ViewModel.ActiveFileName))
            {
                ViewModel.UpdateStatusForEstimate(
                    PageEstimate.ViewModel.EstimateState,
                    PageEstimate.ViewModel.ActiveFileName,
                    PageEstimate.ViewModel.TotalPoints);
            }
            if (e.PropertyName == nameof(PageEstimate.ViewModel.EstimateState) && !PageEstimate.IsRestoringHistory)
            {
                if (PageEstimate.ViewModel.EstimateState == "estimating")
                {
                    LogToConsoleForTab(0, "Fitting the isolated pipe with RANSAC…", "#8a929b");
                }
                else if (PageEstimate.ViewModel.EstimateState == "result")
                {
                    var res = PageEstimate.ViewModel.CurrentResult;
                    double inlierPct = res.InlierPoints * 100.0 / Math.Max(1, PageEstimate.ViewModel.TotalPoints);
                    LogToConsoleForTab(0, $"Converged · {res.InlierPoints:N0} inliers ({inlierPct:F1}%) · RMS {PageEstimate.ViewModel.RmsDisplay} {PageEstimate.ViewModel.SelectedUnit}", "#6fe0a3");
                    LogToConsoleForTab(0, $"Radius of the cylinder: {PageEstimate.ViewModel.RadiusDisplay} {PageEstimate.ViewModel.SelectedUnit}", "#3dc7eb");
                    LogToConsoleForTab(0, "Done.", "#aab1ba");
                }
            }
            if (e.PropertyName == nameof(PageEstimate.ViewModel.SelectedUnit))
            {
                ViewModel.UnitLabel = PageEstimate.ViewModel.SelectedUnit;
                PageBatch.RefreshUnits(PageEstimate.ViewModel.SelectedUnit);
                if (PageSettings.ViewModel.DefaultUnit != PageEstimate.ViewModel.SelectedUnit)
                {
                    PageSettings.ViewModel.DefaultUnit = PageEstimate.ViewModel.SelectedUnit;
                }
            }
        };

        PageEstimate.EstimationCompleted += (s, res) =>
        {
            PageHistory.ViewModel.RecordMeasurement(
                res,
                PageEstimate.ViewModel.TotalPoints,
                "RANSAC",
                PageEstimate.ViewModel.SelectedUnit,
                PageEstimate.CurrentSourceFilePath);
        };

        PageBatch.BatchItemCompleted += (s, info) =>
        {
            PageHistory.ViewModel.RecordMeasurement(
                info.Result,
                info.TotalPoints,
                info.Method,
                PageSettings.ViewModel.DefaultUnit,
                info.FilePath);
        };

        PageHistory.OpenFileRequested += (s, filePath) =>
        {
            if (string.IsNullOrWhiteSpace(filePath) || !System.IO.File.Exists(filePath)) return;
            PushBackHistory(CaptureCurrentNavEntry());
            ApplyTabSelection(4);
            PageSplit.ViewModel.LoadFile(filePath);
        };

        PageEstimate.BeforeWorkspaceChanged += (s, prevSnapshot) =>
        {
            PushBackHistory(new NavEntry(0, prevSnapshot, new List<ConsoleLogEntry>(GetConsoleBuffer(0))));
        };

        PageEstimate.WorkspaceCleared += (s, e) =>
        {
            ClearConsoleForTab(0);
            ApplyTabSelection(4);
        };

        PageBatch.InspectItemRequested += async (s, item) =>
        {
            PushBackHistory(CaptureCurrentNavEntry());
            ApplyTabSelection(4);
            ClearConsoleForTab(4);
            LogToConsoleForTab(4, $"Inspecting from batch: {item.FilePath}", "#aab1ba");
            await PageSplit.LoadBatchItemAsync(item);
        };

        PageSplit.InspectPipeRequested += async (s, req) =>
        {
            PushBackHistory(CaptureCurrentNavEntry());
            ClearConsoleForTab(0);
            ApplyTabSelection(0);
            LogToConsoleForTab(0, $"Isolated pipe: {req.DisplayFileName} ({req.IsolatedPoints.Count:N0} pts)", "#3dc7eb");
            await PageEstimate.LoadIsolatedPipeAsync(req.DisplayFileName, req.SourceFilePath, req.IsolatedPoints);
        };

        PageSplit.ViewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(PageSplit.ViewModel.SplitState))
            {
                if (PageSplit.ViewModel.SplitState == "splitting")
                {
                    LogToConsoleForTab(4, "Running Pipe Identification (PointNet++ ONNX + 3D clustering & RANSAC)…", "#8a929b");
                }
                else if (PageSplit.ViewModel.SplitState == "ready")
                {
                    LogToConsoleForTab(4, $"PointNet++ segmented {PageSplit.ViewModel.AiPipePointsCount:N0} candidate pts in {PageSplit.ViewModel.AiInferenceMs:N0} ms", "#8a929b");
                    LogToConsoleForTab(4, $"Pipe Identification complete · {PageSplit.ViewModel.DetectedPipeCount} pipe cluster(s) in {PageSplit.ViewModel.SplitTimeMs:N0} ms", "#6fe0a3");
                    if (PageSplit.ViewModel.Clusters.Count > 0)
                    {
                        foreach (var c in PageSplit.ViewModel.Clusters)
                        {
                            LogToConsoleForTab(4, $"  {c.DisplayName}: {c.ApproxDiameterMmDisplay} · {c.ApproxLengthDisplay} ({c.PointCountDisplay})", "#3dc7eb");
                        }
                    }
                }
            }

            if (ViewModel.SelectedNavIndex != 4) return;
            if (e.PropertyName is nameof(PageSplit.ViewModel.SplitState)
                or nameof(PageSplit.ViewModel.TotalPoints)
                or nameof(PageSplit.ViewModel.ActiveFileName)
                or nameof(PageSplit.ViewModel.DetectedPipeCount))
            {
                SyncStatusFromSplit();
            }
        };

        // Hook up settings page events
        PageSettings.ViewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(PageSettings.ViewModel.DefaultUnit))
            {
                PageBatch.RefreshUnits(PageSettings.ViewModel.DefaultUnit);
                if (PageEstimate.ViewModel.SelectedUnit != PageSettings.ViewModel.DefaultUnit)
                {
                    PageEstimate.ViewModel.SelectedUnit = PageSettings.ViewModel.DefaultUnit;
                }
            }
            else if (e.PropertyName == nameof(PageSettings.ViewModel.AutoRotateOnLoad))
            {
                PageEstimate.ViewModel.AutoRotate = PageSettings.ViewModel.AutoRotateOnLoad;
                PageSplit.ViewModel.AutoRotate = PageSettings.ViewModel.AutoRotateOnLoad;
            }
            else if (e.PropertyName == nameof(PageSettings.ViewModel.ShowAxisGizmo))
            {
                PageEstimate.ViewModel.ShowAxisGizmo = PageSettings.ViewModel.ShowAxisGizmo;
                PageSplit.ViewModel.ShowAxisGizmo = PageSettings.ViewModel.ShowAxisGizmo;
            }
            else if (e.PropertyName == nameof(PageSettings.ViewModel.LoadFullDensity))
            {
                PageEstimate.ViewModel.LoadFullDensity = PageSettings.ViewModel.LoadFullDensity;
                PageSplit.ViewModel.LoadFullDensity = PageSettings.ViewModel.LoadFullDensity;
            }
            else if (e.PropertyName == nameof(PageSettings.ViewModel.SwapMouseButtons))
            {
                PageEstimate.ViewModel.SwapMouseButtons = PageSettings.ViewModel.SwapMouseButtons;
                PageSplit.ViewModel.SwapMouseButtons = PageSettings.ViewModel.SwapMouseButtons;
            }
            else if (e.PropertyName == nameof(PageSettings.ViewModel.MiddleDragAction))
            {
                PageEstimate.ViewModel.MiddleDragAction = PageSettings.ViewModel.MiddleDragAction;
                PageSplit.ViewModel.MiddleDragAction = PageSettings.ViewModel.MiddleDragAction;
            }
            else if (e.PropertyName == nameof(PageSettings.ViewModel.InvertZoom))
            {
                PageEstimate.ViewModel.InvertZoom = PageSettings.ViewModel.InvertZoom;
                PageSplit.ViewModel.InvertZoom = PageSettings.ViewModel.InvertZoom;
            }
        };

        // Apply saved Settings defaults on startup
        PageEstimate.ViewModel.SelectedUnit = PageSettings.ViewModel.DefaultUnit;
        ViewModel.UnitLabel = PageSettings.ViewModel.DefaultUnit;
        PageBatch.DefaultUnit = PageSettings.ViewModel.DefaultUnit;
        PageEstimate.ViewModel.AutoRotate = PageSettings.ViewModel.AutoRotateOnLoad;
        PageEstimate.ViewModel.ShowAxisGizmo = PageSettings.ViewModel.ShowAxisGizmo;
        PageEstimate.ViewModel.LoadFullDensity = PageSettings.ViewModel.LoadFullDensity;
        PageEstimate.ViewModel.SwapMouseButtons = PageSettings.ViewModel.SwapMouseButtons;
        PageEstimate.ViewModel.MiddleDragAction = PageSettings.ViewModel.MiddleDragAction;
        PageEstimate.ViewModel.InvertZoom = PageSettings.ViewModel.InvertZoom;

        PageSplit.ViewModel.AutoRotate = PageSettings.ViewModel.AutoRotateOnLoad;
        PageSplit.ViewModel.ShowAxisGizmo = PageSettings.ViewModel.ShowAxisGizmo;
        PageSplit.ViewModel.LoadFullDensity = PageSettings.ViewModel.LoadFullDensity;
        PageSplit.ViewModel.SwapMouseButtons = PageSettings.ViewModel.SwapMouseButtons;
        PageSplit.ViewModel.MiddleDragAction = PageSettings.ViewModel.MiddleDragAction;
        PageSplit.ViewModel.InvertZoom = PageSettings.ViewModel.InvertZoom;

        PageSplit.ViewModel.FileLoaded += (s, filePath) =>
        {
            ClearConsoleForTab(4);
            LogToConsoleForTab(4, $"Selected scan: {filePath}", "#aab1ba");
        };

        PageSplit.WorkspaceCleared += (s, e) =>
        {
            ClearConsoleForTab(4);
            SyncStatusFromSplit();
        };
        
        // Initialize status from default landing view (Multi-pipe Segregation)
        SyncStatusFromSplit();
        
        // Set up console toggle events
        PageEstimate.ToggleConsoleRequested += (s, e) =>
        {
            ViewModel.IsConsoleOpen = !ViewModel.IsConsoleOpen;
        };

        PageSplit.ToggleConsoleRequested += (s, e) =>
        {
            ViewModel.IsConsoleOpen = !ViewModel.IsConsoleOpen;
        };

        PageEstimate.ShortcutRequested += (s, key) => HandleShortcutKey(key);
        PageSplit.ShortcutRequested += (s, key) => HandleShortcutKey(key);
    }

    private void OnNavClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out int index))
        {
            NavigateToTab(index);
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        NavigateBack();
    }

    private void OnForwardClick(object sender, RoutedEventArgs e)
    {
        NavigateForward();
    }

    private static bool IsModifierDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool ctrl = IsModifierDown(VirtualKey.Control);
        bool alt = IsModifierDown(VirtualKey.Menu);
        bool shift = IsModifierDown(VirtualKey.Shift);

        string? shortcut = null;
        if (e.Key == VirtualKey.Escape && !ctrl && !alt)
        {
            if (RootGrid.XamlRoot != null && VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot).Count > 0)
            {
                return;
            }
            shortcut = "Escape";
        }
        else if (e.Key == VirtualKey.O && ctrl && !alt && !shift)
        {
            shortcut = "Ctrl+O";
        }
        else if (e.Key == VirtualKey.Left && alt && !ctrl && !shift)
        {
            shortcut = "Alt+Left";
        }
        else if (e.Key == VirtualKey.Right && alt && !ctrl && !shift)
        {
            shortcut = "Alt+Right";
        }

        if (shortcut != null && HandleShortcutKey(shortcut))
        {
            e.Handled = true;
        }
    }

    private bool HandleShortcutKey(string key)
    {
        switch (key)
        {
            case "Escape":
                if (ViewModel.IsConsoleOpen)
                {
                    ViewModel.IsConsoleOpen = false;
                    return true;
                }
                if (ViewModel.SelectedNavIndex == 4 && PageSplit.ViewModel.SelectedCluster != null)
                {
                    PageSplit.ClearClusterSelection();
                    return true;
                }
                return false;

            case "Ctrl+O":
                if (ViewModel.SelectedNavIndex == 1)
                {
                    PageBatch.AddFilesDialog();
                }
                else
                {
                    if (ViewModel.SelectedNavIndex != 4)
                    {
                        NavigateToTab(4);
                    }
                    PageSplit.OpenFileDialog();
                }
                return true;

            case "Alt+Left":
                if (_backStack.Count > 0)
                {
                    NavigateBack();
                    return true;
                }
                return false;

            case "Alt+Right":
                if (_forwardStack.Count > 0)
                {
                    NavigateForward();
                    return true;
                }
                return false;

            default:
                return false;
        }
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var props = e.GetCurrentPoint(RootGrid).Properties;
        if (props.IsXButton1Pressed)
        {
            NavigateBack();
            e.Handled = true;
        }
        else if (props.IsXButton2Pressed)
        {
            NavigateForward();
            e.Handled = true;
        }
    }

    private void PushBackHistory(NavEntry entry)
    {
        _backStack.Add(entry);
        if (_backStack.Count > MaxNavHistoryEntries)
        {
            _backStack.RemoveAt(0);
        }
        _forwardStack.Clear();
        UpdateNavHistoryButtons();
    }

    private void NavigateBack()
    {
        if (_backStack.Count == 0) return;

        var target = _backStack[^1];
        _backStack.RemoveAt(_backStack.Count - 1);
        _forwardStack.Add(CaptureCurrentNavEntry());
        RestoreNavEntry(target);
        UpdateNavHistoryButtons();
    }

    private void NavigateForward()
    {
        if (_forwardStack.Count == 0) return;

        var target = _forwardStack[^1];
        _forwardStack.RemoveAt(_forwardStack.Count - 1);
        _backStack.Add(CaptureCurrentNavEntry());
        if (_backStack.Count > MaxNavHistoryEntries)
        {
            _backStack.RemoveAt(0);
        }
        RestoreNavEntry(target);
        UpdateNavHistoryButtons();
    }

    private NavEntry CaptureCurrentNavEntry()
    {
        return new NavEntry(
            ViewModel.SelectedNavIndex,
            ViewModel.SelectedNavIndex == 0 ? PageEstimate.CaptureSnapshot() : null,
            ViewModel.SelectedNavIndex == 0 ? new List<ConsoleLogEntry>(GetConsoleBuffer(0)) : null);
    }

    private void RestoreNavEntry(NavEntry entry)
    {
        if (entry.TabIndex == 0 && entry.EstimateConsoleSnapshot != null)
        {
            _consoleHistoryByTab[0] = new List<ConsoleLogEntry>(entry.EstimateConsoleSnapshot);
        }

        ApplyTabSelection(entry.TabIndex);
        if (entry.TabIndex == 0 && entry.HomeSnapshot != null)
        {
            PageEstimate.RestoreSnapshot(entry.HomeSnapshot);
        }
    }

    private void NavigateToTab(int index)
    {
        if (index == ViewModel.SelectedNavIndex) return;
        PushBackHistory(CaptureCurrentNavEntry());
        ApplyTabSelection(index);
    }

    private void ApplyTabSelection(int index)
    {
        ViewModel.SelectedNavIndex = index;
        UpdateNavIndicators(index);

        PageEstimate.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        PageBatch.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        PageHistory.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
        PageSplit.Visibility = index == 4 ? Visibility.Visible : Visibility.Collapsed;

        if (index == 0)
        {
            ViewModel.UpdateStatusForEstimate(
                PageEstimate.ViewModel.EstimateState,
                PageEstimate.ViewModel.ActiveFileName,
                PageEstimate.ViewModel.TotalPoints);
            RenderConsoleForTab(0);
        }
        else if (index == 4)
        {
            SyncStatusFromSplit();
            RenderConsoleForTab(4);
        }
    }

    private void SyncStatusFromSplit()
    {
        var svm = PageSplit.ViewModel;
        string displayFile = string.IsNullOrWhiteSpace(svm.ActiveFileName) || svm.ActiveFileName == "No file loaded"
            ? "No file"
            : svm.ActiveFileName;

        ViewModel.ActiveFileName = displayFile;
        ViewModel.PointCountLabel = svm.TotalPoints > 0 ? $"{svm.TotalPoints:N0} points" : "- points";

        switch (svm.SplitState)
        {
            case "empty":
                ViewModel.StatusText = "No file loaded";
                ViewModel.StatusDotColor = "#f5b754";
                break;
            case "splitting":
                ViewModel.StatusText = "Splitting pipes…";
                ViewModel.StatusDotColor = "#3dc7eb";
                break;
            case "ready":
                ViewModel.StatusText = $"Split complete · {svm.DetectedPipeCount} pipe(s)";
                ViewModel.StatusDotColor = "#6fe0a3";
                break;
            default:
                ViewModel.StatusText = displayFile == "No file" ? "No file loaded" : $"Ready · {displayFile}";
                ViewModel.StatusDotColor = "#8fd8ff";
                break;
        }
    }

    private void UpdateNavHistoryButtons()
    {
        bool canGoBack = _backStack.Count > 0;
        bool canGoForward = _forwardStack.Count > 0;

        BackButton.IsEnabled = canGoBack;
        BackButtonIcon.Foreground = UiThemeHelpers.GetBrush(canGoBack ? "#dfe3e8" : "#505862");

        ForwardButton.IsEnabled = canGoForward;
        ForwardButtonIcon.Foreground = UiThemeHelpers.GetBrush(canGoForward ? "#dfe3e8" : "#505862");
    }

    private void UpdateNavIndicators(int selectedIndex)
    {
        bool isHomeOrEstimate = selectedIndex == 4 || selectedIndex == 0;
        NavSplitIndicator.Visibility = isHomeOrEstimate ? Visibility.Visible : Visibility.Collapsed;
        NavBatchIndicator.Visibility = selectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        NavHistoryIndicator.Visibility = selectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        NavSettingsIndicator.Visibility = selectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;

        // Reset colors
        SetIconColor(NavSplit, "#8b939c");
        SetIconColor(NavBatch, "#8b939c");
        SetIconColor(NavHistory, "#8b939c");
        SetIconColor(NavSettings, "#8b939c");

        // Set active color
        if (isHomeOrEstimate)
        {
            SetIconColor(NavSplit, "#3dc7eb");
        }
        else
        {
            switch (selectedIndex)
            {
                case 1: SetIconColor(NavBatch, "#3dc7eb"); break;
                case 2: SetIconColor(NavHistory, "#3dc7eb"); break;
                case 3: SetIconColor(NavSettings, "#3dc7eb"); break;
            }
        }
    }

    private void SetIconColor(Button btn, string hex)
    {
        if (btn.Content is Grid grid)
        {
            foreach (var child in grid.Children)
            {
                if (child is FontIcon icon)
                {
                    icon.Foreground = UiThemeHelpers.GetBrush(hex);
                }
            }
        }
    }

    // --- Console Overlay Logic ---
    private static int NormalizeConsoleTab(int tabIndex) => tabIndex == 0 ? 0 : 4;

    private List<ConsoleLogEntry> GetConsoleBuffer(int tabIndex)
    {
        int key = NormalizeConsoleTab(tabIndex);
        if (!_consoleHistoryByTab.TryGetValue(key, out var list))
        {
            list = new List<ConsoleLogEntry>();
            _consoleHistoryByTab[key] = list;
        }
        return list;
    }

    private void ClearConsoleForTab(int tabIndex)
    {
        GetConsoleBuffer(tabIndex).Clear();
        if (NormalizeConsoleTab(ViewModel.SelectedNavIndex) == NormalizeConsoleTab(tabIndex))
        {
            ClearConsoleUiLines();
        }
    }

    private void LogToConsoleForTab(int tabIndex, string message, string colorHex = "#aab1ba")
    {
        var entry = new ConsoleLogEntry(DateTime.Now.ToString("HH:mm:ss"), message, colorHex);
        GetConsoleBuffer(tabIndex).Add(entry);
        if (NormalizeConsoleTab(ViewModel.SelectedNavIndex) == NormalizeConsoleTab(tabIndex))
        {
            AppendConsoleUiLine(entry);
        }
    }

    private void RenderConsoleForTab(int tabIndex)
    {
        ClearConsoleUiLines();
        foreach (var entry in GetConsoleBuffer(tabIndex))
        {
            AppendConsoleUiLine(entry);
        }
    }

    private void ClearConsoleUiLines()
    {
        // Keep only the blinking cursor
        if (ConsoleLines.Children.Count > 0)
        {
            var cursor = ConsoleLines.Children[^1];
            ConsoleLines.Children.Clear();
            ConsoleLines.Children.Add(cursor);
        }
    }

    private void OnConsoleClose(object sender, RoutedEventArgs e) => ViewModel.IsConsoleOpen = false;

    private void OnConsoleClear(object sender, RoutedEventArgs e)
    {
        ClearConsoleForTab(ViewModel.SelectedNavIndex);
    }

    public void LogToConsole(string message, string colorHex = "#aab1ba")
    {
        LogToConsoleForTab(ViewModel.SelectedNavIndex, message, colorHex);
    }

    private void AppendConsoleUiLine(ConsoleLogEntry entry)
    {
        var grid = new Grid { ColumnSpacing = 11 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var timeBlock = new TextBlock
        {
            Text = entry.Timestamp,
            FontSize = 12,
            Foreground = UiThemeHelpers.GetBrush("#566069"),
            FontFamily = new FontFamily("Cascadia Mono, Consolas")
        };

        var msgBlock = new TextBlock
        {
            Text = entry.Message,
            FontSize = 12,
            Foreground = UiThemeHelpers.GetBrush(entry.ColorHex),
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetColumn(msgBlock, 1);

        grid.Children.Add(timeBlock);
        grid.Children.Add(msgBlock);

        // Insert before the blinking cursor
        if (ConsoleLines.Children.Count > 0)
        {
            ConsoleLines.Children.Insert(ConsoleLines.Children.Count - 1, grid);
        }
        else
        {
            ConsoleLines.Children.Add(grid);
        }

        if (ConsoleLines.Parent is ScrollViewer sv)
        {
            sv.UpdateLayout();
            sv.ChangeView(null, sv.ScrollableHeight, null);
        }
    }

    private void OnConsoleDragStart(object sender, PointerRoutedEventArgs e)
    {
        if (_resizeDirection != ResizeDirection.None) return;
        var pointerPoint = e.GetCurrentPoint(ConsoleCanvas);
        _pointerX = pointerPoint.Position.X;
        _pointerY = pointerPoint.Position.Y;
        _isDraggingConsole = true;
        ((UIElement)sender).CapturePointer(e.Pointer);
    }

    private void OnConsoleDrag(object sender, PointerRoutedEventArgs e)
    {
        if (_isDraggingConsole)
        {
            var pointerPoint = e.GetCurrentPoint(ConsoleCanvas);
            double deltaX = pointerPoint.Position.X - _pointerX;
            double deltaY = pointerPoint.Position.Y - _pointerY;

            double currentLeft = double.IsNaN(Canvas.GetLeft(ConsolePanel)) ? 312 : Canvas.GetLeft(ConsolePanel);
            double currentTop = double.IsNaN(Canvas.GetTop(ConsolePanel)) ? 350 : Canvas.GetTop(ConsolePanel);

            double maxLeft = ConsoleCanvas.ActualWidth > 0 ? Math.Max(0, ConsoleCanvas.ActualWidth - ConsolePanel.Width) : double.MaxValue;
            double maxTop = ConsoleCanvas.ActualHeight > 0 ? Math.Max(0, ConsoleCanvas.ActualHeight - ConsolePanel.Height) : double.MaxValue;

            Canvas.SetLeft(ConsolePanel, Math.Clamp(currentLeft + deltaX, 0, maxLeft));
            Canvas.SetTop(ConsolePanel, Math.Clamp(currentTop + deltaY, 0, maxTop));

            _pointerX = pointerPoint.Position.X;
            _pointerY = pointerPoint.Position.Y;
        }
    }

    private void OnConsoleDragEnd(object sender, PointerRoutedEventArgs e)
    {
        _isDraggingConsole = false;
        ((UIElement)sender).ReleasePointerCapture(e.Pointer);
    }

    private void OnConsoleResizeStart(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not ResizeHandle handle || handle.Direction == ResizeDirection.None) return;

        var pointerPoint = e.GetCurrentPoint(ConsoleCanvas);
        _resizeDirection = handle.Direction;
        _resizeStartPointerX = pointerPoint.Position.X;
        _resizeStartPointerY = pointerPoint.Position.Y;
        _resizeStartLeft = double.IsNaN(Canvas.GetLeft(ConsolePanel)) ? 312 : Canvas.GetLeft(ConsolePanel);
        _resizeStartTop = double.IsNaN(Canvas.GetTop(ConsolePanel)) ? 350 : Canvas.GetTop(ConsolePanel);
        _resizeStartWidth = double.IsNaN(ConsolePanel.Width) ? ConsolePanel.ActualWidth : ConsolePanel.Width;
        _resizeStartHeight = double.IsNaN(ConsolePanel.Height) ? ConsolePanel.ActualHeight : ConsolePanel.Height;

        handle.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnConsoleResize(object sender, PointerRoutedEventArgs e)
    {
        if (_resizeDirection == ResizeDirection.None) return;

        var pos = e.GetCurrentPoint(ConsoleCanvas).Position;
        double dx = pos.X - _resizeStartPointerX;
        double dy = pos.Y - _resizeStartPointerY;

        double canvasW = ConsoleCanvas.ActualWidth > 0 ? ConsoleCanvas.ActualWidth : 1600;
        double canvasH = ConsoleCanvas.ActualHeight > 0 ? ConsoleCanvas.ActualHeight : 1000;

        double newLeft = _resizeStartLeft;
        double newTop = _resizeStartTop;
        double newWidth = _resizeStartWidth;
        double newHeight = _resizeStartHeight;

        if (_resizeDirection is ResizeDirection.Right or ResizeDirection.TopRight or ResizeDirection.BottomRight)
        {
            double maxW = Math.Max(MinConsoleWidth, canvasW - _resizeStartLeft);
            newWidth = Math.Clamp(_resizeStartWidth + dx, MinConsoleWidth, maxW);
        }
        else if (_resizeDirection is ResizeDirection.Left or ResizeDirection.TopLeft or ResizeDirection.BottomLeft)
        {
            double maxW = Math.Max(MinConsoleWidth, _resizeStartLeft + _resizeStartWidth);
            newWidth = Math.Clamp(_resizeStartWidth - dx, MinConsoleWidth, maxW);
            newLeft = _resizeStartLeft + (_resizeStartWidth - newWidth);
        }

        if (_resizeDirection is ResizeDirection.Bottom or ResizeDirection.BottomLeft or ResizeDirection.BottomRight)
        {
            double maxH = Math.Max(MinConsoleHeight, canvasH - _resizeStartTop);
            newHeight = Math.Clamp(_resizeStartHeight + dy, MinConsoleHeight, maxH);
        }
        else if (_resizeDirection is ResizeDirection.Top or ResizeDirection.TopLeft or ResizeDirection.TopRight)
        {
            double maxH = Math.Max(MinConsoleHeight, _resizeStartTop + _resizeStartHeight);
            newHeight = Math.Clamp(_resizeStartHeight - dy, MinConsoleHeight, maxH);
            newTop = _resizeStartTop + (_resizeStartHeight - newHeight);
        }

        Canvas.SetLeft(ConsolePanel, newLeft);
        Canvas.SetTop(ConsolePanel, newTop);
        ConsolePanel.Width = newWidth;
        ConsolePanel.Height = newHeight;
        e.Handled = true;
    }

    private void OnConsoleResizeEnd(object sender, PointerRoutedEventArgs e)
    {
        if (_resizeDirection == ResizeDirection.None) return;
        _resizeDirection = ResizeDirection.None;
        ((UIElement)sender).ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void OnConsoleCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ConsoleCanvas.ActualWidth <= 0 || ConsoleCanvas.ActualHeight <= 0) return;

        double w = Math.Min(ConsolePanel.Width, Math.Max(MinConsoleWidth, ConsoleCanvas.ActualWidth));
        double h = Math.Min(ConsolePanel.Height, Math.Max(MinConsoleHeight, ConsoleCanvas.ActualHeight));
        ConsolePanel.Width = w;
        ConsolePanel.Height = h;

        double left = double.IsNaN(Canvas.GetLeft(ConsolePanel)) ? 312 : Canvas.GetLeft(ConsolePanel);
        double top = double.IsNaN(Canvas.GetTop(ConsolePanel)) ? 350 : Canvas.GetTop(ConsolePanel);
        Canvas.SetLeft(ConsolePanel, Math.Clamp(left, 0, Math.Max(0, ConsoleCanvas.ActualWidth - w)));
        Canvas.SetTop(ConsolePanel, Math.Clamp(top, 0, Math.Max(0, ConsoleCanvas.ActualHeight - h)));
    }
}
