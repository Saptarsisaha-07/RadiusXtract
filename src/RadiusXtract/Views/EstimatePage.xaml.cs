// SPDX-License-Identifier: BSD-4-Clause

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RadiusXtract.ViewModels;
using RadiusXtract.Helpers;
using RadiusXtract.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Threading.Tasks;
using WinRT.Interop;

namespace RadiusXtract.Views;

public sealed partial class EstimatePage : UserControl
{
    public EstimateViewModel ViewModel { get; } = new();

    public event EventHandler? ToggleConsoleRequested;
    public event EventHandler<PipeResult>? EstimationCompleted;
    public event EventHandler<HomeWorkspaceSnapshot>? BeforeWorkspaceChanged;
    public event EventHandler? WorkspaceCleared;
    public event EventHandler<string>? ShortcutRequested;

    public bool IsRestoringHistory { get; private set; }
    public string? CurrentSourceFilePath => _cachedFilePath;

    private bool _isResultsPanelOpen = false;
    private bool _isGpuReady = false;
    private List<Vector3>? _cachedPoints;
    private int[]? _cachedLabels;
    private PipeResult? _cachedResult;
    private string? _cachedFilePath;

    public EstimatePage()
    {
        this.InitializeComponent();

        this.Loaded += OnLoaded;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await InitializeGpuViewportAsync();
    }

    private async Task InitializeGpuViewportAsync()
    {
        try
        {
            await PointCloudViewportBridge.InitializeViewerAsync(GpuViewport, OnGpuWebMessageReceived);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"GPU Viewport Initialization Exception: {ex.Message}");
        }
    }

    private void OnGpuWebMessageReceived(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (doc.RootElement.TryGetProperty("type", out var typeProp))
            {
                string? msgType = typeProp.GetString();
                if (msgType == "ready")
                {
                    _isGpuReady = true;
                    UpdateGpuOptions();

                    if (_cachedPoints != null && _cachedPoints.Count > 0)
                    {
                        UploadPointsToGpu(_cachedPoints, _cachedLabels, _cachedResult);
                        if (_cachedResult != null)
                        {
                            UpdateGpuCylinder(_cachedResult);
                        }
                    }
                }
                else if (msgType == "shortcut" && doc.RootElement.TryGetProperty("key", out var keyProp))
                {
                    string? key = keyProp.GetString();
                    if (!string.IsNullOrEmpty(key))
                    {
                        ShortcutRequested?.Invoke(this, key);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"WebMessage error: {ex.Message}");
        }
    }

    public async Task LoadIsolatedPipeAsync(
        string displayFileName,
        string? sourceFilePath,
        List<Vector3> isolatedPoints)
    {
        if (isolatedPoints == null || isolatedPoints.Count == 0) return;

        _cachedFilePath = sourceFilePath;
        _cachedPoints = isolatedPoints;
        _cachedLabels = null;
        _cachedResult = null;

        ViewModel.SetActiveFileName(displayFileName);
        ViewModel.TotalPoints = isolatedPoints.Count;
        ViewModel.PipePointsCount = 0;
        ViewModel.ClutterPointsCount = 0;
        ViewModel.FitTimeMs = 0;
        ViewModel.ShowOverlay = false;
        ViewModel.ShowOutliers = false;
        ViewModel.ShowGrid = true;
        ViewModel.EstimateProgress = 0;
        ViewModel.EstimateState = "idle";
        ViewModel.FitStatusMessage = "Isolated pipe loaded. Running single-pipe estimation...";

        UploadPointsToGpu(isolatedPoints, null, null);
        UpdateGpuOptions();
        SetResultsPanelOpen(true);

        ViewModel.EstimateState = "estimating";
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var labels = new int[isolatedPoints.Count];
        var fit = await Task.Run(() => CylinderFitter.Fit(isolatedPoints, displayFileName, labels));
        if (!ReferenceEquals(_cachedPoints, isolatedPoints)) return;
        if (!fit.HasFit)
        {
            ViewModel.FitStatusMessage = "No cylinder met the fitting criteria for this cluster.";
            ViewModel.EstimateState = "idle";
            return;
        }

        _cachedResult = fit;
        _cachedLabels = labels;
        ViewModel.FitTimeMs = timer.ElapsedMilliseconds;
        ViewModel.PipePointsCount = fit.InlierPoints;
        ViewModel.ClutterPointsCount = isolatedPoints.Count - fit.InlierPoints;
        ViewModel.CurrentResult = fit;
        ViewModel.EstimateProgress = 100;
        ViewModel.EstimateState = "result";
        ViewModel.ColorMode = "fit";
        RbFit.IsChecked = true;
        UploadPointsToGpu(isolatedPoints, labels, fit);
        EstimationCompleted?.Invoke(this, fit);
    }

    private void UploadPointsToGpu(List<Vector3> points, int[]? labels, PipeResult? result)
    {
        if (!_isGpuReady || points.Count == 0) return;
        int limit = ViewModel.LoadFullDensity ? PcdReader.DefaultMaxLoadPoints : 25_000;
        var (preview, previewLabels) = PcdReader.Downsample(points, labels, limit);
        float[]? classes = null;
        float[]? outliers = null;
        if (previewLabels != null)
        {
            classes = new float[previewLabels.Length];
            outliers = new float[previewLabels.Length];
            for (int i = 0; i < previewLabels.Length; i++)
            {
                classes[i] = previewLabels[i];
                outliers[i] = 1 - previewLabels[i];
            }
        }
        PointCloudViewportBridge.UploadPointCloud(GpuViewport.CoreWebView2, preview, outliers, classes);
        if (result != null) UpdateGpuCylinder(result);
        UpdateGpuOptions();
    }

    private void UpdateGpuOptions()
    {
        if (!_isGpuReady) return;
        var msg = new
        {
            type = "setOptions",
            pointSize = ViewModel.PointSize,
            colorMode = ViewModel.ColorMode?.ToLower() ?? "axis",
            showOutliers = ViewModel.ShowOutliers,
            showOverlay = ViewModel.ShowOverlay,
            showGrid = ViewModel.ShowGrid,
            autoOrbit = ViewModel.AutoRotate,
            showAxisGizmo = ViewModel.ShowAxisGizmo,
            swapMouseButtons = ViewModel.SwapMouseButtons,
            middleDragAction = ViewModel.MiddleDragAction,
            invertZoom = ViewModel.InvertZoom,
            selectedCluster = -1.0,
            hideClutter = false
        };
        SendJsonToGpu(msg);
    }

    private void UpdateGpuCylinder(PipeResult res)
    {
        if (!_isGpuReady) return;
        var msg = new
        {
            type = "setCylinder",
            center = new[] { (float)res.CenterX, (float)res.CenterY, (float)res.CenterZ },
            axis = new[] { (float)res.AxisX, (float)res.AxisY, (float)res.AxisZ },
            radius = (float)res.EstimatedRadius,
            length = (float)res.Length
        };
        SendJsonToGpu(msg);
    }

    private void SendJsonToGpu(object payload)
    {
        PointCloudViewportBridge.SendJson(GpuViewport?.CoreWebView2, payload);
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModel.SelectedUnit))
        {
            if (ViewModel.SelectedUnit == "m" && RbM != null) RbM.IsChecked = true;
            else if (ViewModel.SelectedUnit == "in" && RbIn != null) RbIn.IsChecked = true;
            else if (RbMm != null) RbMm.IsChecked = true;
        }
        if (!_isGpuReady) return;
        if (e.PropertyName == nameof(ViewModel.LoadFullDensity) && _cachedPoints != null)
        {
            UploadPointsToGpu(_cachedPoints, _cachedLabels, _cachedResult);
        }

        if (e.PropertyName == nameof(ViewModel.ColorMode) ||
            e.PropertyName == nameof(ViewModel.PointSize) ||
            e.PropertyName == nameof(ViewModel.ShowOutliers) ||
            e.PropertyName == nameof(ViewModel.ShowOverlay) ||
            e.PropertyName == nameof(ViewModel.ShowGrid) ||
            e.PropertyName == nameof(ViewModel.AutoRotate) ||
            e.PropertyName == nameof(ViewModel.ShowAxisGizmo) ||
            e.PropertyName == nameof(ViewModel.SwapMouseButtons) ||
            e.PropertyName == nameof(ViewModel.MiddleDragAction) ||
            e.PropertyName == nameof(ViewModel.InvertZoom))
        {
            UpdateGpuOptions();
        }
        else if (!IsRestoringHistory && e.PropertyName == nameof(ViewModel.CurrentResult) && ViewModel.CurrentResult != null)
        {
            UpdateConfidenceBar();
        }
    }

    private void OnConfidenceTrackSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateConfidenceBar();
    }

    private void UpdateConfidenceBar()
    {
        if (ConfidenceTrack == null || ConfidenceFill == null) return;
        double pct = Math.Clamp(ViewModel.ConfidenceWidth / 100.0, 0.0, 1.0);
        ConfidenceFill.Width = ConfidenceTrack.ActualWidth * pct;
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.HasPointCloud && string.IsNullOrEmpty(_cachedFilePath)) return;
        BeforeWorkspaceChanged?.Invoke(this, CaptureSnapshot());
        RestoreSnapshot(new HomeWorkspaceSnapshot { ViewModelResult = new PipeResult() });
        WorkspaceCleared?.Invoke(this, EventArgs.Empty);
    }

    public HomeWorkspaceSnapshot CaptureSnapshot()
    {
        return new HomeWorkspaceSnapshot
        {
            FilePath = _cachedFilePath,
            ActiveFileName = ViewModel.ActiveFileName,
            EstimateState = ViewModel.EstimateState,
            CachedPoints = _cachedPoints,
            CachedLabels = _cachedLabels,
            CachedResult = _cachedResult,
            ViewModelResult = ViewModel.CurrentResult,
            TotalPoints = ViewModel.TotalPoints,
            PipePointsCount = ViewModel.PipePointsCount,
            ClutterPointsCount = ViewModel.ClutterPointsCount,
            FitTimeMs = ViewModel.FitTimeMs,
            FitStatusMessage = ViewModel.FitStatusMessage,
            ColorMode = ViewModel.ColorMode,
            PointSize = ViewModel.PointSize,
            ShowOverlay = ViewModel.ShowOverlay,
            ShowOutliers = ViewModel.ShowOutliers,
            ShowGrid = ViewModel.ShowGrid,
        };
    }

    public void RestoreSnapshot(HomeWorkspaceSnapshot snap)
    {
        if (snap.FilePath == _cachedFilePath
            && ReferenceEquals(snap.CachedPoints, _cachedPoints)
            && ReferenceEquals(snap.CachedResult, _cachedResult)
            && snap.EstimateState == ViewModel.EstimateState)
        {
            return;
        }

        IsRestoringHistory = true;
        try
        {
            _cachedFilePath = snap.FilePath;
            _cachedPoints = snap.CachedPoints;
            _cachedLabels = snap.CachedLabels;
            _cachedResult = snap.CachedResult;

            ViewModel.SetActiveFileName(snap.ActiveFileName);
            ViewModel.TotalPoints = snap.TotalPoints;
            ViewModel.PipePointsCount = snap.PipePointsCount;
            ViewModel.ClutterPointsCount = snap.ClutterPointsCount;
            ViewModel.FitTimeMs = snap.FitTimeMs;
            ViewModel.FitStatusMessage = snap.FitStatusMessage;
            ViewModel.ShowOverlay = snap.ShowOverlay;
            ViewModel.ShowOutliers = snap.ShowOutliers;
            ViewModel.ShowGrid = snap.ShowGrid;
            ViewModel.PointSize = snap.PointSize;
            ViewModel.ColorMode = snap.ColorMode;
            SyncColorModeRadios(snap.ColorMode);
            ViewModel.CurrentResult = snap.ViewModelResult;
            ViewModel.EstimateProgress = snap.EstimateState == "result" ? 100 : 0;
            ViewModel.EstimateState = snap.EstimateState;
            UpdateConfidenceBar();

            if (!snap.HasPointCloud)
            {
                SendJsonToGpu(new { type = "clearPoints" });
                SetResultsPanelOpen(false, animate: false);
            }
            else
            {
                UploadPointsToGpu(snap.CachedPoints!, snap.CachedLabels, snap.CachedResult);
                UpdateGpuOptions();
                SetResultsPanelOpen(true, animate: false);
            }
        }
        finally
        {
            IsRestoringHistory = false;
        }
    }

    private void SyncColorModeRadios(string? colorMode)
    {
        if (string.Equals(colorMode, "axis", StringComparison.OrdinalIgnoreCase) && RbAxis != null) RbAxis.IsChecked = true;
        else if (string.Equals(colorMode, "depth", StringComparison.OrdinalIgnoreCase) && RbDepth != null) RbDepth.IsChecked = true;
        else if (RbFit != null) RbFit.IsChecked = true;
    }

    private void OnResetViewClick(object sender, RoutedEventArgs e)
    {
        SendJsonToGpu(new { type = "resetView" });
    }

    private void OnFitToViewClick(object sender, RoutedEventArgs e)
    {
        SendJsonToGpu(new { type = "fitToView" });
    }

    private void OnToggleAutoOrbitClick(object sender, RoutedEventArgs e)
    {
        ViewModel.AutoRotate = !ViewModel.AutoRotate;
        UpdateGpuOptions();
    }

    private void OnUnitChanged(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag != null)
        {
            ViewModel.SelectedUnit = rb.Tag.ToString() ?? "mm";
        }
    }

    private void OnColorModeChanged(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag != null)
        {
            ViewModel.ColorMode = rb.Tag.ToString() ?? "axis";
            UpdateGpuOptions();
        }
    }

    private void OnConsoleClick(object sender, RoutedEventArgs e)
    {
        ToggleConsoleRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnToggleResultsClick(object sender, RoutedEventArgs e)
    {
        SetResultsPanelOpen(!_isResultsPanelOpen);
    }

    private void SetResultsPanelOpen(bool open, bool animate = true)
    {
        _isResultsPanelOpen = open;
        UiThemeHelpers.SlidePanel(ResultsPanelTransform, open ? 0 : 368, animate);
        ToggleResultsIcon.Glyph = _isResultsPanelOpen ? "\uE76C" : "\uE76B";
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        var report = ViewModel.GetReportText();
        var dataPackage = new Windows.ApplicationModel.DataTransfer.DataPackage();
        dataPackage.SetText(report);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dataPackage);
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        string baseName = Path.GetFileNameWithoutExtension(_cachedFilePath ?? ViewModel.ActiveFileName);
        if (string.IsNullOrWhiteSpace(baseName) || baseName == "No file loaded")
        {
            baseName = "PointCloud";
        }
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            baseName = baseName.Replace(c, '_');
        }

        var window = (Application.Current as App)?.MainWindow;
        IntPtr hwnd = window != null ? WindowNative.GetWindowHandle(window) : IntPtr.Zero;

        string? selectedPath = SaveFileDialogHelper.ShowSaveDialog(
            hwnd,
            $"RadiusXtract_Report_{baseName}",
            ".txt",
            "Text File",
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));

        if (!string.IsNullOrWhiteSpace(selectedPath))
        {
            var report = ViewModel.GetReportText();
            await File.WriteAllTextAsync(selectedPath, report);
        }
    }
}
