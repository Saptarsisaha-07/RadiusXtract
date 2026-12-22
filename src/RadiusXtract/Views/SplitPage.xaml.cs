// SPDX-License-Identifier: BSD-3-Clause

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RadiusXtract.Helpers;
using RadiusXtract.Models;
using RadiusXtract.Services;
using RadiusXtract.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace RadiusXtract.Views;

public sealed record IsolatedPipeRequest(
    string DisplayFileName,
    string? SourceFilePath,
    List<Vector3> IsolatedPoints);

public sealed partial class SplitPage : UserControl
{
    public string SupportedFormats => string.Join(" \u00b7 ", LidarConversionService.SupportedExtensions);

    public SplitViewModel ViewModel { get; } = new();

    public event EventHandler<IsolatedPipeRequest>? InspectPipeRequested;
    public event EventHandler? ToggleConsoleRequested;
    public event EventHandler? WorkspaceCleared;
    public event EventHandler<string>? ShortcutRequested;

    private bool _isPanelOpen = false;
    private bool _isGpuReady;
    private List<Vector3>? _rawPoints;
    private List<Vector3>? _cachedPoints;
    private PipeSplitResult? _splitResult;
    private string? _cachedFilePath;
    private CancellationTokenSource? _splitCts;

    public SplitPage()
    {
        this.InitializeComponent();
        this.Loaded += OnLoaded;

        ViewModel.FileLoaded += OnFileLoaded;
        ViewModel.SplitRequested += OnSplitRequested;
        ViewModel.InspectRequested += OnInspectRequested;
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
            System.Diagnostics.Debug.WriteLine($"SplitPage WebView2 init failed: {ex.Message}");
        }
    }

    private void OnGpuWebMessageReceived(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (!doc.RootElement.TryGetProperty("type", out var typeProp)) return;

            string? msgType = typeProp.GetString();
            if (msgType == "ready")
            {
                _isGpuReady = true;
                UpdateGpuOptions();
                if (_cachedPoints != null && _cachedPoints.Count > 0)
                {
                    UploadCachedCloudToGpu();
                }
            }
            else if (msgType == "clusterClicked" && doc.RootElement.TryGetProperty("clusterId", out var cidProp))
            {
                int clusterId = cidProp.GetInt32();
                var match = ViewModel.Clusters.FirstOrDefault(c => c.ClusterId == clusterId);
                if (match != null)
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        ViewModel.SelectedCluster = match;
                        ClustersListView?.ScrollIntoView(match);
                    });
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
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SplitPage WebMessage error: {ex.Message}");
        }
    }

    private void CancelPendingSplit()
    {
        var cts = _splitCts;
        _splitCts = null;
        if (cts != null)
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    private int _loadVersion;

    private async void OnFileLoaded(object? sender, string filePath)
    {
        CancelPendingSplit();
        int version = ++_loadVersion;
        _cachedFilePath = filePath;
        _rawPoints = null;
        _cachedPoints = null;
        _splitResult = null;
        PointCloudViewportBridge.SendJson(GpuViewport.CoreWebView2, new { type = "clearPoints" });
        try
        {
            string pcdPath = filePath;
            if (LidarConversionService.Instance.RequiresConversion(filePath))
            {
                ViewModel.StatusMessage = $"Converting {Path.GetExtension(filePath)} scan...";
                var progress = new Progress<string>(message =>
                {
                    if (version == _loadVersion) ViewModel.StatusMessage = message;
                });
                var converted = await LidarConversionService.Instance.ConvertToPcdAsync(filePath, progress);
                if (version != _loadVersion) return;
                if (!converted.Success) throw new IOException(converted.ErrorMessage);
                pcdPath = converted.ConvertedPcdPath;
            }

            ViewModel.StatusMessage = "Loading point cloud...";
            var raw = await Task.Run(() => PcdReader.Read(pcdPath));
            if (version != _loadVersion) return;
            if (raw.Count == 0) throw new InvalidDataException("No readable points in the scan.");
            _rawPoints = raw;
            _cachedPoints = ApplyDensityFilter(raw, ViewModel.LoadFullDensity);
            ViewModel.TotalPoints = _cachedPoints.Count;
            ViewModel.SplitState = "idle";
            ViewModel.SplitProgress = 0;
            ViewModel.StatusMessage = $"Loaded {_cachedPoints.Count:N0} points. Click Pipe Identification to begin.";
            UploadCachedCloudToGpu();
            SetPanelOpen(true);
        }
        catch (Exception ex)
        {
            if (version != _loadVersion) return;
            ViewModel.StatusMessage = $"Could not open scan: {ex.Message}";
            ViewModel.SplitState = "empty";
        }
    }

    private async void OnSplitRequested(object? sender, EventArgs e)
    {
        if (_cachedPoints != null && _cachedPoints.Count > 0)
        {
            await ExecuteSplitAsync(_cachedPoints);
        }
    }

    public async Task LoadBatchItemAsync(BatchFileItem item)
    {
        CancelPendingSplit();
        int version = ++_loadVersion;
        string pcdPath = !string.IsNullOrWhiteSpace(item.ConvertedPcdPath) && File.Exists(item.ConvertedPcdPath)
            ? item.ConvertedPcdPath
            : item.FilePath;

        if (!File.Exists(pcdPath) || LidarConversionService.Instance.RequiresConversion(pcdPath))
        {
            ViewModel.LoadFile(item.FilePath);
            return;
        }

        List<Vector3> rawPoints;
        try
        {
            rawPoints = await Task.Run(() => PcdReader.Read(pcdPath));
        }
        catch (IOException)
        {
            if (version == _loadVersion) ViewModel.LoadFile(item.FilePath);
            return;
        }
        catch (InvalidDataException)
        {
            if (version == _loadVersion) ViewModel.LoadFile(item.FilePath);
            return;
        }
        if (version != _loadVersion) return;
        if (rawPoints.Count == 0)
        {
            ViewModel.LoadFile(item.FilePath);
            return;
        }

        var points = ApplyDensityFilter(rawPoints, ViewModel.LoadFullDensity);
        _cachedFilePath = item.FilePath;
        _rawPoints = rawPoints;
        _cachedPoints = points;
        _splitResult = null;

        ViewModel.ActiveFileName = Path.GetFileName(item.FilePath);
        ViewModel.Clusters.Clear();
        ViewModel.SelectedCluster = null;
        ViewModel.DetectedPipeCount = 0;
        ViewModel.TotalPoints = points.Count;
        ViewModel.HideClutter = false;
        ViewModel.SplitState = "idle";

        UploadCachedCloudToGpu();
        SetPanelOpen(true);
        await ExecuteSplitAsync(points);

        if (version == _loadVersion && ReferenceEquals(_cachedPoints, points) && ViewModel.Clusters.Count == 1)
        {
            ViewModel.SelectedCluster = ViewModel.Clusters[0];
        }
    }

    private async Task ExecuteSplitAsync(List<Vector3> points)
    {
        CancelPendingSplit();
        var cts = new CancellationTokenSource();
        _splitCts = cts;

        ViewModel.SplitState = "splitting";
        ViewModel.SplitProgress = 5;
        ViewModel.AiPipePointsCount = 0;
        ViewModel.AiInferenceMs = 0;
        ViewModel.StatusMessage = "Running PointNet++ segmentation & 3D pipe clustering...";
        ViewModel.Clusters.Clear();
        ViewModel.SelectedCluster = null;

        PipeSplitResult splitResult;
        try
        {
            var progress = new Progress<double>(p =>
            {
                if (ReferenceEquals(_cachedPoints, points) && !cts.IsCancellationRequested)
                {
                    ViewModel.SplitProgress = Math.Clamp((int)Math.Round(p * 100.0), 5, 99);
                }
            });

            splitResult = await PipeSplitter.SplitWithDeepSegAsync(points, progress, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_cachedPoints, points))
            {
                ViewModel.SplitProgress = 0;
                ViewModel.SplitState = "idle";
                ViewModel.StatusMessage = $"Pipe identification failed: {ex.Message}";
            }
            return;
        }
        finally
        {
            if (ReferenceEquals(_splitCts, cts))
            {
                _splitCts = null;
            }
            cts.Dispose();
        }

        if (!ReferenceEquals(_cachedPoints, points)) return;

        _splitResult = splitResult;
        ViewModel.PipePointsCount = splitResult.PipePointsCount;
        ViewModel.ClutterPointsCount = splitResult.ClutterPointsCount;
        ViewModel.AiPipePointsCount = splitResult.AiPipePointsCount;
        ViewModel.AiInferenceMs = splitResult.AiInferenceMs;
        ViewModel.SplitTimeMs = splitResult.ElapsedMs;

        ViewModel.Clusters.Clear();
        foreach (var c in splitResult.Clusters)
        {
            ViewModel.Clusters.Add(c);
        }
        ViewModel.DetectedPipeCount = splitResult.Clusters.Count;
        ViewModel.SplitProgress = 100;
        ViewModel.SplitState = "ready";

        ViewModel.StatusMessage = splitResult.Clusters.Count > 0
            ? $"Found {splitResult.Clusters.Count} pipe cluster(s). Click any pipe in 3D or in the list, then Isolate & Estimate."
            : "No distinct pipe clusters detected. Try enabling full density in Settings.";

        if (_isGpuReady)
        {
            PointCloudViewportBridge.UpdateLabels(GpuViewport?.CoreWebView2, splitResult.PointClusterIds);
            UpdateGpuOptions();
        }
    }

    private async void OnInspectRequested(object? sender, EventArgs e)
    {
        await InspectSelectedPipeAsync();
    }

    private async void OnClusterDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (ViewModel.CanInspectSelected) await InspectSelectedPipeAsync();
    }

    private int _inspectionRequest;

    private async Task InspectSelectedPipeAsync()
    {
        var preview = _cachedPoints;
        var raw = _rawPoints;
        var split = _splitResult;
        var selection = ViewModel.SelectedCluster;
        if (preview == null || split == null || selection == null) return;

        int request = ++_inspectionRequest;
        var isolated = await Task.Run(() => raw != null && raw.Count > preview.Count
            ? PipeSplitter.ExtractDenseCluster(raw, preview, split, selection.ClusterId)
            : PipeSplitter.ExtractIsolatedPoints(preview, split, selection.ClusterId));
        if (request != _inspectionRequest || !ReferenceEquals(split, _splitResult)
            || !ReferenceEquals(selection, ViewModel.SelectedCluster) || Visibility != Visibility.Visible) return;

        if (isolated.Count < 20)
        {
            ViewModel.StatusMessage = "Selected cluster has too few points to fit a cylinder.";
            return;
        }

        string baseName = ViewModel.ActiveFileName;
        string displayName = $"{baseName} · {ViewModel.SelectedCluster.DisplayName}";
        InspectPipeRequested?.Invoke(this, new IsolatedPipeRequest(displayName, _cachedFilePath, isolated));
    }

    private void UploadCachedCloudToGpu()
    {
        if (!_isGpuReady || _cachedPoints == null || _cachedPoints.Count == 0) return;

        float[]? labelFloats = null;
        if (_splitResult != null && _splitResult.PointClusterIds.Length == _cachedPoints.Count)
        {
            labelFloats = new float[_cachedPoints.Count];
            for (int i = 0; i < _cachedPoints.Count; i++)
            {
                labelFloats[i] = _splitResult.PointClusterIds[i];
            }
        }

        PointCloudViewportBridge.UploadPointCloud(GpuViewport?.CoreWebView2, _cachedPoints, null, labelFloats);
        UpdateGpuOptions();
    }

    private void UpdateGpuOptions()
    {
        if (!_isGpuReady) return;

        string colorMode = _splitResult != null ? "cluster" : "axis";
        double selectedCluster = ViewModel.SelectedCluster?.ClusterId ?? -1.0;

        PointCloudViewportBridge.SendJson(GpuViewport?.CoreWebView2, new
        {
            type = "setOptions",
            pointSize = ViewModel.PointSize,
            colorMode,
            selectedCluster,
            hideClutter = ViewModel.HideClutter,
            showOutliers = false,
            showOverlay = false,
            showGrid = ViewModel.ShowGrid,
            autoOrbit = ViewModel.AutoRotate,
            showAxisGizmo = ViewModel.ShowAxisGizmo,
            swapMouseButtons = ViewModel.SwapMouseButtons,
            middleDragAction = ViewModel.MiddleDragAction,
            invertZoom = ViewModel.InvertZoom
        });
    }

    private static List<Vector3> ApplyDensityFilter(List<Vector3> rawPoints, bool fullDensity)
    {
        int targetMax = fullDensity ? PcdReader.DefaultMaxLoadPoints : 35_000;
        return PcdReader.Downsample(rawPoints, targetMax);
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ViewModel.SelectedCluster)
            or nameof(ViewModel.HideClutter)
            or nameof(ViewModel.PointSize)
            or nameof(ViewModel.ShowGrid)
            or nameof(ViewModel.AutoRotate)
            or nameof(ViewModel.ShowAxisGizmo)
            or nameof(ViewModel.SwapMouseButtons)
            or nameof(ViewModel.MiddleDragAction)
            or nameof(ViewModel.InvertZoom))
        {
            UpdateGpuOptions();
        }
        else if (e.PropertyName == nameof(ViewModel.LoadFullDensity) && _rawPoints != null && _rawPoints.Count > 0)
        {
            var filtered = ApplyDensityFilter(_rawPoints, ViewModel.LoadFullDensity);
            if (_cachedPoints == null || filtered.Count != _cachedPoints.Count)
            {
                CancelPendingSplit();
                _cachedPoints = filtered;
                _splitResult = null;
                ViewModel.Clusters.Clear();
                ViewModel.SelectedCluster = null;
                ViewModel.DetectedPipeCount = 0;
                ViewModel.PipePointsCount = 0;
                ViewModel.ClutterPointsCount = 0;
                ViewModel.SplitTimeMs = 0;
                ViewModel.SplitProgress = 0;
                ViewModel.HideClutter = false;
                ViewModel.TotalPoints = filtered.Count;
                ViewModel.StatusMessage = $"Density updated to {filtered.Count:N0} points. Click 'Pipe Identification' to re-run.";
                ViewModel.SplitState = "idle";
                UploadCachedCloudToGpu();
            }
        }
    }

    public void OpenFileDialog() => OnOpenFileClick(this, new RoutedEventArgs());

    public void ClearClusterSelection() => ViewModel.SelectedCluster = null;

    private async void OnOpenFileClick(object sender, RoutedEventArgs e)
    {
        var file = await PointCloudPickerHelper.PickSingleScanAsync();
        if (file != null)
        {
            ViewModel.LoadFile(file.Path);
        }
    }

    private void OnEmptyStateClick(object sender, PointerRoutedEventArgs e)
    {
        OnOpenFileClick(sender, e);
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        CancelPendingSplit();
        ++_loadVersion;
        _cachedFilePath = null;
        _rawPoints = null;
        _cachedPoints = null;
        _splitResult = null;
        ViewModel.ResetWorkspace();
        SetPanelOpen(false);
        PointCloudViewportBridge.SendJson(GpuViewport?.CoreWebView2, new { type = "clearPoints" });
        WorkspaceCleared?.Invoke(this, EventArgs.Empty);
    }

    private void OnConsoleClick(object sender, RoutedEventArgs e)
    {
        ToggleConsoleRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Load point cloud";
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsContentVisible = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var file = items.OfType<StorageFile>().FirstOrDefault();
            if (file != null && LidarConversionService.Instance.IsSupportedFormat(file.Path))
            {
                ViewModel.LoadFile(file.Path);
            }
        }
    }

    private void OnResetViewClick(object sender, RoutedEventArgs e)
    {
        PointCloudViewportBridge.SendJson(GpuViewport?.CoreWebView2, new { type = "resetView" });
    }

    private void OnFitToViewClick(object sender, RoutedEventArgs e)
    {
        PointCloudViewportBridge.SendJson(GpuViewport?.CoreWebView2, new { type = "fitToView" });
    }

    private void OnClearSelectionClick(object sender, RoutedEventArgs e)
    {
        ViewModel.SelectedCluster = null;
    }

    private void OnTogglePanelClick(object sender, RoutedEventArgs e)
    {
        SetPanelOpen(!_isPanelOpen);
    }

    private void SetPanelOpen(bool open, bool animate = true)
    {
        _isPanelOpen = open;
        UiThemeHelpers.SlidePanel(PanelTransform, open ? 0 : 368, animate);
        TogglePanelIcon.Glyph = _isPanelOpen ? "\uE76C" : "\uE76B";
    }
}
