using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RadiusXtract.ViewModels;
using RadiusXtract.Helpers;
using RadiusXtract.Models;
using RadiusXtract.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace RadiusXtract.Views;

public sealed partial class EstimatePage : UserControl
{
    public EstimateViewModel ViewModel { get; } = new();

    public event EventHandler? ToggleConsoleRequested;
    public event EventHandler<PipeResult>? EstimationCompleted;
    public event EventHandler<HomeWorkspaceSnapshot>? BeforeWorkspaceChanged;
    public event EventHandler? WorkspaceCleared;

    public bool IsRestoringHistory { get; private set; }

    private bool _isResultsPanelOpen = true;
    private bool _isGpuReady = false;
    private List<Vector3>? _rawPoints;
    private int[]? _rawLabels;
    private List<Vector3>? _cachedPoints;
    private int[]? _cachedLabels;
    private PipeResult? _cachedResult;
    private string? _cachedFilePath;

    public EstimatePage()
    {
        this.InitializeComponent();

        this.Loaded += OnLoaded;
        ViewModel.FileLoaded += OnFileLoaded;
        ViewModel.EstimateRequested += OnEstimateRequested;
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
            await GpuViewport.EnsureCoreWebView2Async();
            GpuViewport.CoreWebView2.WebMessageReceived += OnGpuWebMessageReceived;

            string htmlPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "pointcloud_viewer.html");
            if (File.Exists(htmlPath))
            {
                GpuViewport.CoreWebView2.Navigate(htmlPath);
            }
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
            if (doc.RootElement.TryGetProperty("type", out var typeProp) && typeProp.GetString() == "ready")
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
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"WebMessage error: {ex.Message}");
        }
    }

    private void OnFileLoaded(object? sender, string filePath)
    {
        _cachedFilePath = filePath;
        Task.Run(async () =>
        {
            try
            {
                string pcdPathToRead = filePath;

                // Check if raw LiDAR conversion is required (.laz, .las, .ply, etc.)
                if (LidarConversionService.Instance.RequiresConversion(filePath))
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        ViewModel.AiStatusMessage = $"Converting raw LiDAR ({Path.GetExtension(filePath).ToUpperInvariant()}) to origin-shifted PCD...";
                        ViewModel.EstimateProgress = 5;
                    });

                    var conversionProgress = new Progress<string>(msg =>
                    {
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            ViewModel.AiStatusMessage = msg;
                        });
                    });

                    var convResult = await LidarConversionService.Instance.ConvertToPcdAsync(filePath, conversionProgress);
                    if (!convResult.Success)
                    {
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            ViewModel.AiStatusMessage = $"LiDAR conversion failed: {convResult.ErrorMessage}";
                            ViewModel.EstimateProgress = 0;
                        });
                        return;
                    }

                    pcdPathToRead = convResult.ConvertedPcdPath;
                }

                DispatcherQueue.TryEnqueue(() =>
                {
                    ViewModel.AiStatusMessage = "Loading point cloud...";
                });

                var rawPoints = PcdReader.Read(pcdPathToRead, PcdReader.DefaultMaxLoadPoints, out int totalFilePoints);
                var points = ApplyDensityFilter(rawPoints, ViewModel.LoadFullDensity);

                if (points.Count == 0)
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!string.Equals(_cachedFilePath, filePath, StringComparison.OrdinalIgnoreCase)) return;
                        ViewModel.AiStatusMessage = "No points could be loaded from the point cloud.";
                        ViewModel.TotalPoints = 0;
                    });
                    return;
                }

                string statusMsg = totalFilePoints > rawPoints.Count
                    ? $"Loaded {points.Count:N0} sampled points (from {totalFilePoints:N0} in file). Click 'Estimate radius' to begin."
                    : "Point cloud loaded. Click 'Estimate radius' to begin AI analysis.";

                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!string.Equals(_cachedFilePath, filePath, StringComparison.OrdinalIgnoreCase)) return;

                    _rawPoints = rawPoints;
                    _rawLabels = null;
                    _cachedPoints = points;
                    _cachedLabels = null;
                    _cachedResult = null;

                    ViewModel.TotalPoints = points.Count;
                    ViewModel.PipePointsCount = 0;
                    ViewModel.ClutterPointsCount = 0;
                    ViewModel.AiInferenceTimeMs = 0;
                    ViewModel.AiStatusMessage = statusMsg;
                    ViewModel.EstimateProgress = 0;
                    ViewModel.EstimateState = "idle";

                    UploadPointsToGpu(points, null, null);
                    UpdateGpuOptions();
                });
            }
            catch (Exception ex)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    ViewModel.AiStatusMessage = $"Error loading point cloud: {ex.Message}";
                });
            }
        });
    }

    public async Task LoadBatchResultAsync(BatchFileItem item)
    {
        if (item.FitResult == null)
        {
            ViewModel.LoadFile(item.FilePath);
            return;
        }

        string pcdPath = !string.IsNullOrWhiteSpace(item.ConvertedPcdPath) && File.Exists(item.ConvertedPcdPath)
            ? item.ConvertedPcdPath
            : item.FilePath;

        if (!File.Exists(pcdPath) || LidarConversionService.Instance.RequiresConversion(pcdPath))
        {
            ViewModel.LoadFile(item.FilePath);
            return;
        }

        var rawPoints = await Task.Run(() => PcdReader.Read(pcdPath));
        if (rawPoints.Count == 0)
        {
            ViewModel.LoadFile(item.FilePath);
            return;
        }

        _cachedFilePath = item.FilePath;
        _rawPoints = rawPoints;
        _rawLabels = item.RawLabels;

        var (points, labels) = ApplyDensityFilter(rawPoints, item.RawLabels, ViewModel.LoadFullDensity);
        if (labels == null)
        {
            labels = new int[points.Count];
            Array.Fill(labels, 1);
        }

        int pipeCount = 0;
        for (int i = 0; i < labels.Length; i++)
        {
            if (labels[i] == 1) pipeCount++;
        }

        ViewModel.SetActiveFileName(Path.GetFileName(item.FilePath));
        ViewModel.TotalPoints = points.Count;
        ViewModel.PipePointsCount = pipeCount;
        ViewModel.ClutterPointsCount = Math.Max(0, points.Count - pipeCount);
        ViewModel.EngineHardware = string.IsNullOrWhiteSpace(item.EngineHardware) ? "Batch Result" : item.EngineHardware;
        ViewModel.ShowOverlay = false;
        ViewModel.ShowOutliers = false;
        ViewModel.AiStatusMessage = "Loaded batch result in Home. Toggle layers or click 'Estimate radius' to re-run.";

        ApplyFitResultToUi(points, labels, item.FitResult, item.InferenceTimeMs, emitHistory: false);
        UpdateGpuOptions();
    }

    private void ApplyFitResultToUi(List<Vector3> points, int[] labels, PipeResult fitResult, long inferenceTimeMs, bool emitHistory)
    {
        ViewModel.AiInferenceTimeMs = inferenceTimeMs;
        ViewModel.CurrentResult = fitResult;
        ViewModel.EstimateProgress = 100;
        ViewModel.EstimateState = "result";

        _cachedPoints = points;
        _cachedLabels = labels;
        _cachedResult = fitResult;

        if (ViewModel.UseAiSegregation && ViewModel.ColorMode != "ai")
        {
            ViewModel.ColorMode = "ai";
            if (RbAi != null) RbAi.IsChecked = true;
        }
        else if (!ViewModel.UseAiSegregation && ViewModel.ColorMode == "ai")
        {
            ViewModel.ColorMode = "axis";
            if (RbAxis != null) RbAxis.IsChecked = true;
        }

        UploadPointsToGpu(points, labels, fitResult);
        if (emitHistory)
        {
            EstimationCompleted?.Invoke(this, fitResult);
        }
    }

    private async void OnEstimateRequested(object? sender, EventArgs e)
    {
        if (_cachedPoints != null && _cachedPoints.Count > 0)
        {
            await ExecuteEstimationAsync(_cachedPoints, _cachedFilePath);
        }
    }

    private async Task ExecuteEstimationAsync(List<Vector3> points, string? filePath)
    {
        string fileName = Path.GetFileName(filePath ?? ViewModel.ActiveFileName);
        
        DispatcherQueue.TryEnqueue(() =>
        {
            ViewModel.EstimateState = "estimating";
            ViewModel.EstimateProgress = 10;
            ViewModel.TotalPoints = points.Count;
        });

        var sw = System.Diagnostics.Stopwatch.StartNew();
        int[] labels;
        List<Vector3> pointsToFit;

        if (ViewModel.UseAiSegregation)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                ViewModel.AiStatusMessage = "Running PointNet++ segmentation on GPU...";
            });

            var progressHandler = new Progress<double>(p =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    ViewModel.EstimateProgress = 10 + (int)(p * 60); // 10% to 70%
                });
            });

            try
            {
                labels = await DeepSegEngine.Instance.PredictLabelsAsync(points, cellSize: 0.5f, maxPoints: 2048, progress: progressHandler);
                string hw = DeepSegEngine.Instance.UsedDirectML ? "DirectML GPU" : "CPU Multi-Thread";
                DispatcherQueue.TryEnqueue(() => ViewModel.EngineHardware = hw);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"AI Inference Exception: {ex.Message}");
                labels = new int[points.Count];
                Array.Fill(labels, 1);
                DispatcherQueue.TryEnqueue(() => ViewModel.EngineHardware = "CPU Fallback");
            }

            int pipeCount = 0;
            var filteredPoints = new List<Vector3>(points.Count);
            for (int i = 0; i < points.Count; i++)
            {
                if (labels[i] == 1)
                {
                    pipeCount++;
                    filteredPoints.Add(points[i]);
                }
            }

            DispatcherQueue.TryEnqueue(() =>
            {
                ViewModel.PipePointsCount = pipeCount;
                ViewModel.ClutterPointsCount = points.Count - pipeCount;
            });

            // If AI detected a meaningful pipe segment (at least 100 points), fit to segmented points.
            if (filteredPoints.Count >= 100)
            {
                pointsToFit = filteredPoints;
            }
            else
            {
                pointsToFit = points;
                DispatcherQueue.TryEnqueue(() =>
                {
                    ViewModel.AiStatusMessage = "Low AI pipe consensus; fitting cylinder across full point cloud...";
                });
            }
        }
        else
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                ViewModel.AiStatusMessage = "Running Algebraic Taubin/RANSAC fitting...";
                ViewModel.EstimateProgress = 50;
                ViewModel.PipePointsCount = points.Count;
                ViewModel.ClutterPointsCount = 0;
                ViewModel.EngineHardware = "Algebraic (No AI)";
            });

            labels = new int[points.Count];
            Array.Fill(labels, 1);
            pointsToFit = points;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            ViewModel.AiStatusMessage = "Refining cylinder parameters...";
            ViewModel.EstimateProgress = 80;
        });

        var fitResult = await Task.Run(() => CylinderFitter.Fit(pointsToFit, fileName));
        sw.Stop();

        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyFitResultToUi(points, labels, fitResult, sw.ElapsedMilliseconds, emitHistory: true);
        });
    }

    private void UploadPointsToGpu(List<Vector3> points, int[]? labels, PipeResult? result)
    {
        if (!_isGpuReady || points.Count == 0) return;

        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;

        float[] posArray = new float[points.Count * 3];
        float[] outlierArray = new float[points.Count];
        float[] labelArray = new float[points.Count];

        Vector3 axisDir = result != null && (result.AxisX != 0 || result.AxisY != 0 || result.AxisZ != 0)
            ? Vector3.Normalize(new Vector3((float)result.AxisX, (float)result.AxisY, (float)result.AxisZ))
            : Vector3.UnitZ;
        Vector3 axisCenter = result != null ? new Vector3((float)result.CenterX, (float)result.CenterY, (float)result.CenterZ) : Vector3.Zero;
        float targetRadius = result != null ? (float)result.EstimatedRadius : 0.05f;
        // Match CylinderFitter.PhysicalTolerance (8 mm) so every point rejected from fitting or inliers is highlighted
        const float outlierTol = 0.008f;
        bool hasAiFilter = ViewModel.UseAiSegregation && ViewModel.PipePointsCount >= 100 && labels != null;

        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Z < minZ) minZ = p.Z;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
            if (p.Z > maxZ) maxZ = p.Z;

            posArray[i * 3] = p.X;
            posArray[i * 3 + 1] = p.Y;
            posArray[i * 3 + 2] = p.Z;

            if (result != null)
            {
                bool isAiClutter = hasAiFilter && i < labels!.Length && labels[i] == 0;
                var relP = p - axisCenter;
                float distAxis = Vector3.Cross(relP, axisDir).Length();
                bool isGeomOutlier = Math.Abs(distAxis - targetRadius) > outlierTol;
                outlierArray[i] = (isAiClutter || isGeomOutlier) ? 1.0f : 0.0f;
            }

            labelArray[i] = (labels != null && i < labels.Length) ? labels[i] : 1.0f;
        }

        float cx = (minX + maxX) / 2f;
        float cy = (minY + maxY) / 2f;
        float cz = (minZ + maxZ) / 2f;
        float modelRad = Math.Max(maxX - minX, Math.Max(maxY - minY, maxZ - minZ)) / 2f;
        if (modelRad < 0.001f) modelRad = 1.0f;

        bool hasOutliers = result != null;
        bool hasLabels = labels != null;

        SendJsonToGpu(new
        {
            type = "loadPointsBegin",
            totalPoints = points.Count,
            hasOutliers,
            hasLabels,
            center = new[] { cx, cy, cz },
            boundsMin = new[] { minX, minY, minZ },
            boundsMax = new[] { maxX, maxY, maxZ },
            modelRadius = modelRad
        });

        // Stream in <= 32k-point chunks (< 1 MB JSON each) so WebView2 IPC never stalls or crashes.
        const int chunkPoints = 32_768;
        byte[] posChunkBytes = new byte[Math.Min(chunkPoints, points.Count) * 3 * sizeof(float)];
        byte[]? outChunkBytes = hasOutliers ? new byte[Math.Min(chunkPoints, points.Count) * sizeof(float)] : null;
        byte[]? lblChunkBytes = hasLabels ? new byte[Math.Min(chunkPoints, points.Count) * sizeof(float)] : null;

        for (int offset = 0; offset < points.Count; offset += chunkPoints)
        {
            int count = Math.Min(chunkPoints, points.Count - offset);
            int byteLen3 = count * 3 * sizeof(float);
            int byteLen1 = count * sizeof(float);

            Buffer.BlockCopy(posArray, offset * 3 * sizeof(float), posChunkBytes, 0, byteLen3);
            string posBase64 = Convert.ToBase64String(posChunkBytes, 0, byteLen3);

            string? outBase64 = null;
            if (outChunkBytes != null)
            {
                Buffer.BlockCopy(outlierArray, offset * sizeof(float), outChunkBytes, 0, byteLen1);
                outBase64 = Convert.ToBase64String(outChunkBytes, 0, byteLen1);
            }

            string? lblBase64 = null;
            if (lblChunkBytes != null)
            {
                Buffer.BlockCopy(labelArray, offset * sizeof(float), lblChunkBytes, 0, byteLen1);
                lblBase64 = Convert.ToBase64String(lblChunkBytes, 0, byteLen1);
            }

            SendJsonToGpu(new
            {
                type = "loadPointsChunk",
                offset,
                count,
                pointsBase64 = posBase64,
                outliersBase64 = outBase64,
                labelsBase64 = lblBase64
            });
        }

        SendJsonToGpu(new
        {
            type = "loadPointsEnd",
            totalPoints = points.Count
        });

        if (result != null)
        {
            UpdateGpuCylinder(result);
        }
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
            invertZoom = ViewModel.InvertZoom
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
            length = (float)res.Length,
            rms = (float)res.RmsError
        };
        SendJsonToGpu(msg);
    }

    private void SendJsonToGpu(object payload)
    {
        if (GpuViewport?.CoreWebView2 == null) return;
        string json = JsonSerializer.Serialize(payload);
        GpuViewport.CoreWebView2.PostWebMessageAsJson(json);
    }

    private static List<Vector3> ApplyDensityFilter(List<Vector3> rawPoints, bool fullDensity)
    {
        return ApplyDensityFilter(rawPoints, null, fullDensity).Points;
    }

    private static (List<Vector3> Points, int[]? Labels) ApplyDensityFilter(
        List<Vector3> rawPoints, int[]? rawLabels, bool fullDensity, int customLimit = 25_000)
    {
        int targetMax = fullDensity ? PcdReader.DefaultMaxLoadPoints : customLimit;
        if (rawPoints.Count <= targetMax)
            return (rawPoints, rawLabels);

        int step = (int)Math.Ceiling(rawPoints.Count / (double)targetMax);
        int cap = rawPoints.Count / step + 1;
        var sampled = new List<Vector3>(cap);
        var sampledLabels = rawLabels != null ? new List<int>(cap) : null;
        for (int i = 0; i < rawPoints.Count; i += step)
        {
            sampled.Add(rawPoints[i]);
            if (sampledLabels != null && i < rawLabels!.Length)
            {
                sampledLabels.Add(rawLabels[i]);
            }
        }
        return (sampled, sampledLabels?.ToArray());
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModel.SelectedUnit))
        {
            if (ViewModel.SelectedUnit == "m" && RbM != null) RbM.IsChecked = true;
            else if (ViewModel.SelectedUnit == "in" && RbIn != null) RbIn.IsChecked = true;
            else if (RbMm != null) RbMm.IsChecked = true;
        }
        else if (e.PropertyName == nameof(ViewModel.LoadFullDensity) && _rawPoints != null && _rawPoints.Count > 0)
        {
            var filtered = ApplyDensityFilter(_rawPoints, ViewModel.LoadFullDensity);
            if (_cachedPoints == null || filtered.Count != _cachedPoints.Count)
            {
                _cachedPoints = filtered;
                _cachedLabels = null;
                _cachedResult = null;
                ViewModel.TotalPoints = filtered.Count;
                ViewModel.PipePointsCount = 0;
                ViewModel.ClutterPointsCount = 0;
                ViewModel.ShowOverlay = false;
                ViewModel.ShowOutliers = false;
                ViewModel.EstimateState = "idle";
                UploadPointsToGpu(filtered, null, null);
                UpdateGpuOptions();
            }
        }

        if (!_isGpuReady) return;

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
            UpdateGpuCylinder(ViewModel.CurrentResult);
            if (_cachedPoints != null && _cachedPoints.Count > 0)
            {
                UploadPointsToGpu(_cachedPoints, _cachedLabels, ViewModel.CurrentResult);
            }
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

    private async void OnOpenFileClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.ViewMode = PickerViewMode.List;
        picker.SuggestedStartLocation = PickerLocationId.Downloads;
        picker.FileTypeFilter.Add(".pcd");
        picker.FileTypeFilter.Add(".laz");
        picker.FileTypeFilter.Add(".las");
        picker.FileTypeFilter.Add(".ply");
        picker.FileTypeFilter.Add(".xyz");
        picker.FileTypeFilter.Add(".pts");
        picker.FileTypeFilter.Add(".txt");
        picker.FileTypeFilter.Add(".e57");

        var window = (Application.Current as App)?.MainWindow;
        if (window != null)
        {
            var hwnd = WindowNative.GetWindowHandle(window);
            InitializeWithWindow.Initialize(picker, hwnd);
        }

        var file = await picker.PickSingleFileAsync();
        if (file != null)
        {
            OpenFileWithHistory(file.Path);
        }
    }

    public void OpenFileWithHistory(string filePath)
    {
        BeforeWorkspaceChanged?.Invoke(this, CaptureSnapshot());
        ViewModel.LoadFile(filePath);
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.HasPointCloud && string.IsNullOrEmpty(_cachedFilePath)) return;
        BeforeWorkspaceChanged?.Invoke(this, CaptureSnapshot());
        RestoreSnapshot(new HomeWorkspaceSnapshot { ViewModelResult = StubData.GetDefaultResult() });
        WorkspaceCleared?.Invoke(this, EventArgs.Empty);
    }

    public HomeWorkspaceSnapshot CaptureSnapshot()
    {
        return new HomeWorkspaceSnapshot
        {
            FilePath = _cachedFilePath,
            ActiveFileName = ViewModel.ActiveFileName,
            EstimateState = ViewModel.EstimateState,
            RawPoints = _rawPoints,
            RawLabels = _rawLabels,
            CachedPoints = _cachedPoints,
            CachedLabels = _cachedLabels,
            CachedResult = _cachedResult,
            ViewModelResult = ViewModel.CurrentResult,
            TotalPoints = ViewModel.TotalPoints,
            PipePointsCount = ViewModel.PipePointsCount,
            ClutterPointsCount = ViewModel.ClutterPointsCount,
            AiInferenceTimeMs = ViewModel.AiInferenceTimeMs,
            EngineHardware = ViewModel.EngineHardware,
            AiStatusMessage = ViewModel.AiStatusMessage,
            ColorMode = ViewModel.ColorMode,
            PointSize = ViewModel.PointSize,
            ShowOverlay = ViewModel.ShowOverlay,
            ShowOutliers = ViewModel.ShowOutliers,
            ShowGrid = ViewModel.ShowGrid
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
            _rawPoints = snap.RawPoints;
            _rawLabels = snap.RawLabels;
            _cachedPoints = snap.CachedPoints;
            _cachedLabels = snap.CachedLabels;
            _cachedResult = snap.CachedResult;

            ViewModel.SetActiveFileName(snap.ActiveFileName);
            ViewModel.TotalPoints = snap.TotalPoints;
            ViewModel.PipePointsCount = snap.PipePointsCount;
            ViewModel.ClutterPointsCount = snap.ClutterPointsCount;
            ViewModel.AiInferenceTimeMs = snap.AiInferenceTimeMs;
            ViewModel.EngineHardware = snap.EngineHardware;
            ViewModel.AiStatusMessage = snap.AiStatusMessage;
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
            }
            else
            {
                UploadPointsToGpu(snap.CachedPoints!, snap.CachedLabels, snap.CachedResult);
                UpdateGpuOptions();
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
        else if (RbAi != null) RbAi.IsChecked = true;
    }

    private void OnEmptyStateClick(object sender, PointerRoutedEventArgs e)
    {
        OnOpenFileClick(sender, e);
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
                OpenFileWithHistory(file.Path);
            }
        }
    }

    private void OnResetViewClick(object sender, RoutedEventArgs e)
    {
        SendJsonToGpu(new { type = "resetView" });
    }

    private void OnFitToViewClick(object sender, RoutedEventArgs e)
    {
        SendJsonToGpu(new { type = "fitToView" });
    }

    private void OnToggleOverlayClick(object sender, RoutedEventArgs e)
    {
        ViewModel.ShowOverlay = !ViewModel.ShowOverlay;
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
        _isResultsPanelOpen = !_isResultsPanelOpen;

        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        var animation = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = _isResultsPanelOpen ? 0 : 368,
            Duration = new Duration(TimeSpan.FromMilliseconds(250)),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseInOut }
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animation, ResultsPanelTransform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animation, "X");

        storyboard.Children.Add(animation);
        storyboard.Begin();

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
