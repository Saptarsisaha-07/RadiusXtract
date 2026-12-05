using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RadiusXtract.Models;
using RadiusXtract.ViewModels;
using RadiusXtract.Views;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace RadiusXtract;

public sealed partial class MainWindow : Window
{
    private readonly AppShellViewModel ViewModel;
    private sealed record NavEntry(int TabIndex, HomeWorkspaceSnapshot? HomeSnapshot);
    private const int MaxNavHistoryEntries = 10;
    private readonly List<NavEntry> _backStack = new();
    private readonly List<NavEntry> _forwardStack = new();
    private double _pointerX;
    private double _pointerY;
    private bool _isDraggingConsole;

    public MainWindow()
    {
        this.InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        ViewModel = new AppShellViewModel();
        
        // Initial setup
        UpdateNavIndicators(0);
        UpdateNavHistoryButtons();
        PageEstimate.Visibility = Visibility.Visible;
        
        // Subscribe to view model events
        ViewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(ViewModel.StatusText))
                StatusLabel.Text = ViewModel.StatusText;
            if (e.PropertyName == nameof(ViewModel.StatusDotColor))
                StatusDot.Fill = GetSolidColorBrush(ViewModel.StatusDotColor);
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
                    LogToConsole("Running PointNet++ segmentation & RANSAC cylinder fit…", "#8a929b");
                }
                else if (PageEstimate.ViewModel.EstimateState == "result")
                {
                    var res = PageEstimate.ViewModel.CurrentResult;
                    double inlierPct = res.InlierPoints * 100.0 / Math.Max(1, PageEstimate.ViewModel.TotalPoints);
                    LogToConsole($"Converged · {res.InlierPoints:N0} inliers ({inlierPct:F1}%) · RMS {PageEstimate.ViewModel.RmsDisplay} {PageEstimate.ViewModel.SelectedUnit}", "#6fe0a3");
                    LogToConsole($"Radius of the cylinder: {PageEstimate.ViewModel.RadiusDisplay} {PageEstimate.ViewModel.SelectedUnit}", "#3dc7eb");
                    LogToConsole("Done.", "#aab1ba");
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
            string method = PageEstimate.ViewModel.UseAiSegregation ? "AI + RANSAC" : "RANSAC";
            PageHistory.ViewModel.RecordMeasurement(
                res,
                PageEstimate.ViewModel.TotalPoints,
                method,
                PageEstimate.ViewModel.SelectedUnit);
        };

        PageBatch.BatchItemCompleted += (s, info) =>
        {
            PageHistory.ViewModel.RecordMeasurement(
                info.Result,
                info.TotalPoints,
                info.Method,
                PageSettings.ViewModel.DefaultUnit);
        };

        PageEstimate.BeforeWorkspaceChanged += (s, prevSnapshot) =>
        {
            PushBackHistory(new NavEntry(0, prevSnapshot));
        };

        PageEstimate.WorkspaceCleared += (s, e) =>
        {
            OnConsoleClear(this, new RoutedEventArgs());
            ViewModel.UpdateStatusForEstimate("empty");
        };

        PageBatch.InspectItemRequested += async (s, item) =>
        {
            PushBackHistory(new NavEntry(ViewModel.SelectedNavIndex, ViewModel.SelectedNavIndex == 0 ? PageEstimate.CaptureSnapshot() : null));
            ApplyTabSelection(0);
            OnConsoleClear(this, new RoutedEventArgs());
            LogToConsole($"Inspecting from batch: {item.FilePath}", "#aab1ba");
            await PageEstimate.LoadBatchResultAsync(item);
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
            }
            else if (e.PropertyName == nameof(PageSettings.ViewModel.ShowAxisGizmo))
            {
                PageEstimate.ViewModel.ShowAxisGizmo = PageSettings.ViewModel.ShowAxisGizmo;
            }
            else if (e.PropertyName == nameof(PageSettings.ViewModel.LoadFullDensity))
            {
                PageEstimate.ViewModel.LoadFullDensity = PageSettings.ViewModel.LoadFullDensity;
            }
            else if (e.PropertyName == nameof(PageSettings.ViewModel.SwapMouseButtons))
            {
                PageEstimate.ViewModel.SwapMouseButtons = PageSettings.ViewModel.SwapMouseButtons;
            }
            else if (e.PropertyName == nameof(PageSettings.ViewModel.MiddleDragAction))
            {
                PageEstimate.ViewModel.MiddleDragAction = PageSettings.ViewModel.MiddleDragAction;
            }
            else if (e.PropertyName == nameof(PageSettings.ViewModel.InvertZoom))
            {
                PageEstimate.ViewModel.InvertZoom = PageSettings.ViewModel.InvertZoom;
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

        PageEstimate.ViewModel.FileLoaded += (s, filePath) =>
        {
            OnConsoleClear(this, new RoutedEventArgs());
            LogToConsole($"Selected file: {filePath}", "#aab1ba");
        };
        
        // Initialize status
        ViewModel.UpdateStatusForEstimate("empty");
        
        // Set up console toggle event from Estimate page
        PageEstimate.ToggleConsoleRequested += (s, e) =>
        {
            ViewModel.IsConsoleOpen = !ViewModel.IsConsoleOpen;
        };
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
            ViewModel.SelectedNavIndex == 0 ? PageEstimate.CaptureSnapshot() : null);
    }

    private void RestoreNavEntry(NavEntry entry)
    {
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
    }

    private void UpdateNavHistoryButtons()
    {
        bool canGoBack = _backStack.Count > 0;
        bool canGoForward = _forwardStack.Count > 0;

        BackButton.IsEnabled = canGoBack;
        BackButtonIcon.Foreground = GetSolidColorBrush(canGoBack ? "#dfe3e8" : "#505862");

        ForwardButton.IsEnabled = canGoForward;
        ForwardButtonIcon.Foreground = GetSolidColorBrush(canGoForward ? "#dfe3e8" : "#505862");
    }

    private void UpdateNavIndicators(int selectedIndex)
    {
        NavEstimateIndicator.Visibility = selectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        NavBatchIndicator.Visibility = selectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        NavHistoryIndicator.Visibility = selectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        NavSettingsIndicator.Visibility = selectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;

        // Reset colors
        SetIconColor(NavEstimate, "#8b939c");
        SetIconColor(NavBatch, "#8b939c");
        SetIconColor(NavHistory, "#8b939c");
        SetIconColor(NavSettings, "#8b939c");

        // Set active color
        switch (selectedIndex)
        {
            case 0: SetIconColor(NavEstimate, "#3dc7eb"); break;
            case 1: SetIconColor(NavBatch, "#3dc7eb"); break;
            case 2: SetIconColor(NavHistory, "#3dc7eb"); break;
            case 3: SetIconColor(NavSettings, "#3dc7eb"); break;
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
                    icon.Foreground = GetSolidColorBrush(hex);
                }
            }
        }
    }

    // --- Console Overlay Logic ---
    private void OnConsoleClose(object sender, RoutedEventArgs e) => ViewModel.IsConsoleOpen = false;
    
    private void OnConsoleClear(object sender, RoutedEventArgs e)
    {
        // Keep only the blinking cursor
        if (ConsoleLines.Children.Count > 0)
        {
            var cursor = ConsoleLines.Children[^1];
            ConsoleLines.Children.Clear();
            ConsoleLines.Children.Add(cursor);
        }
    }

    public void LogToConsole(string message, string colorHex = "#aab1ba")
    {
        var grid = new Grid { ColumnSpacing = 11 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var timeBlock = new TextBlock
        {
            Text = DateTime.Now.ToString("HH:mm:ss"),
            FontSize = 12,
            Foreground = GetSolidColorBrush("#566069"),
            FontFamily = new FontFamily("Cascadia Mono, Consolas")
        };

        var msgBlock = new TextBlock
        {
            Text = message,
            FontSize = 12,
            Foreground = GetSolidColorBrush(colorHex),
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

            double currentLeft = Canvas.GetLeft(ConsolePanel);
            double currentTop = Canvas.GetTop(ConsolePanel);

            if (double.IsNaN(currentLeft)) currentLeft = 312;
            if (double.IsNaN(currentTop)) currentTop = 350;

            double newLeft = currentLeft + deltaX;
            double newTop = currentTop + deltaY;

            Canvas.SetLeft(ConsolePanel, newLeft);
            Canvas.SetTop(ConsolePanel, newTop);

            _pointerX = pointerPoint.Position.X;
            _pointerY = pointerPoint.Position.Y;
        }
    }

    private void OnConsoleDragEnd(object sender, PointerRoutedEventArgs e)
    {
        _isDraggingConsole = false;
        ((UIElement)sender).ReleasePointerCapture(e.Pointer);
    }

    // Helper
    private SolidColorBrush GetSolidColorBrush(string hex)
    {
        hex = hex.Replace("#", "");
        byte a = 255;
        byte r, g, b;

        if (hex.Length == 8)
        {
            a = Convert.ToByte(hex.Substring(0, 2), 16);
            r = Convert.ToByte(hex.Substring(2, 2), 16);
            g = Convert.ToByte(hex.Substring(4, 2), 16);
            b = Convert.ToByte(hex.Substring(6, 2), 16);
        }
        else if (hex.Length == 6)
        {
            r = Convert.ToByte(hex.Substring(0, 2), 16);
            g = Convert.ToByte(hex.Substring(2, 2), 16);
            b = Convert.ToByte(hex.Substring(4, 2), 16);
        }
        else
        {
            return new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }

        return new SolidColorBrush(Windows.UI.Color.FromArgb(a, r, g, b));
    }
}
