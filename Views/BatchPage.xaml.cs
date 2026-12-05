using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RadiusXtract.Helpers;
using RadiusXtract.Models;
using RadiusXtract.Services;
using RadiusXtract.ViewModels;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace RadiusXtract.Views;

public sealed partial class BatchPage : UserControl
{
    public BatchViewModel ViewModel { get; } = new();
    public string DefaultUnit { get; set; } = "mm";

    public event EventHandler<(PipeResult Result, int TotalPoints, string Method)>? BatchItemCompleted;
    public event EventHandler<BatchFileItem>? InspectItemRequested;

    public BatchPage()
    {
        this.InitializeComponent();
    }

    public void RefreshUnits(string unit)
    {
        DefaultUnit = unit;
        foreach (var item in ViewModel.Files)
        {
            if (item.FitResult != null)
            {
                item.RadiusDisplay = $"{UnitConverter.Format(item.FitResult.EstimatedRadius, DefaultUnit)} {DefaultUnit}";
            }
        }
    }

    private void OnInspectItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is BatchFileItem item && item.CanInspect)
        {
            InspectItemRequested?.Invoke(this, item);
        }
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsProcessing) return;
        ViewModel.Files.Clear();
    }

    private async void OnAddFilesClick(object sender, RoutedEventArgs e)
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
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
        }

        var files = await picker.PickMultipleFilesAsync();
        if (files == null || files.Count == 0) return;

        foreach (var file in files)
        {
            if (ViewModel.Files.Any(f => string.Equals(f.FilePath, file.Path, StringComparison.OrdinalIgnoreCase)))
                continue;

            ViewModel.Files.Add(new BatchFileItem
            {
                FilePath = file.Path,
                FileName = Path.GetFileName(file.Path),
                PointCount = "-",
                Status = "Queued",
                RadiusDisplay = "-"
            });
        }
        ViewModel.NotifyStatsChanged();
    }

    private async void OnStartBatchClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsProcessing) return;

        var queued = ViewModel.Files.Where(f => f.Status == "Queued").ToList();
        if (queued.Count == 0) return;

        bool? useParallel = await PromptProcessingModeAsync(queued.Count);
        if (useParallel == null) return;

        ViewModel.IsProcessing = true;

        try
        {
            if (useParallel.Value)
            {
                await RunBatchParallelAsync(queued);
            }
            else
            {
                foreach (var item in queued)
                {
                    await ProcessItemOnQueueAsync(item);
                }
            }
        }
        finally
        {
            ViewModel.IsProcessing = false;
            ViewModel.NotifyStatsChanged();
        }
    }

    private async Task<bool?> PromptProcessingModeAsync(int fileCount)
    {
        var (sequentialCard, sequentialRadio) = CreateModeOptionCard(
            "Sequential (One-by-one queue)",
            "Processes one pipe after another in order. Keeps CPU and memory usage low so your computer stays responsive.",
            isChecked: true);

        var (parallelCard, parallelRadio) = CreateModeOptionCard(
            "Parallel (Simultaneous)",
            "Processes multiple pipes at the same time for faster total completion. Places heavier load on CPU and memory.",
            isChecked: false);

        void SyncCardBorders()
        {
            sequentialCard.BorderBrush = new SolidColorBrush(sequentialRadio.IsChecked == true
                ? Color.FromArgb(255, 61, 199, 235)
                : Color.FromArgb(255, 48, 56, 66));
            parallelCard.BorderBrush = new SolidColorBrush(parallelRadio.IsChecked == true
                ? Color.FromArgb(255, 61, 199, 235)
                : Color.FromArgb(255, 48, 56, 66));
        }

        sequentialRadio.Checked += (_, _) => SyncCardBorders();
        parallelRadio.Checked += (_, _) => SyncCardBorders();
        SyncCardBorders();

        var contentPanel = new StackPanel
        {
            Spacing = 10,
            MinWidth = 420,
            Children =
            {
                new TextBlock
                {
                    Text = $"Ready to process {fileCount} queued {(fileCount == 1 ? "file" : "files")}. Choose a processing mode:",
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 194, 200, 207)),
                    Margin = new Thickness(0, 0, 0, 4)
                },
                sequentialCard,
                parallelCard
            }
        };

        var dialog = new ContentDialog
        {
            XamlRoot = this.XamlRoot,
            RequestedTheme = ElementTheme.Dark,
            Title = "Choose batch processing mode",
            Content = contentPanel,
            PrimaryButtonText = "Start",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        var dialogResult = await dialog.ShowAsync();
        if (dialogResult != ContentDialogResult.Primary)
        {
            return null;
        }

        return parallelRadio.IsChecked == true;
    }

    private static (Border Card, RadioButton Radio) CreateModeOptionCard(string title, string description, bool isChecked)
    {
        var radio = new RadioButton
        {
            GroupName = "BatchMode",
            IsChecked = isChecked,
            FontWeight = FontWeights.SemiBold,
            Content = title,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 240, 244, 248))
        };

        var desc = new TextBlock
        {
            Text = description,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 154, 162, 171)),
            Margin = new Thickness(28, 2, 0, 0)
        };

        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Background = new SolidColorBrush(Color.FromArgb(255, 18, 22, 28)),
            Child = new StackPanel
            {
                Spacing = 2,
                Children = { radio, desc }
            }
        };

        card.PointerPressed += (_, _) => radio.IsChecked = true;
        return (card, radio);
    }

    private async Task RunBatchParallelAsync(List<BatchFileItem> queued)
    {
        // Pre-initialize the ONNX segmentation model once before concurrent workers start.
        try
        {
            await Task.Run(() => DeepSegEngine.Instance.Initialize());
        }
        catch
        {
            // Individual items handle AI fallback cleanly if model initialization fails.
        }

        int maxConcurrency = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
        using var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency);

        var tasks = queued.Select(async item =>
        {
            await gate.WaitAsync();
            try
            {
                await ProcessItemOnQueueAsync(item);
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks);
    }

    private async Task ProcessItemOnQueueAsync(BatchFileItem item)
    {
        item.Status = "Processing";
        item.StatusColor = "#3dc7eb";
        item.StatusBg = "#243DC7EB";
        item.DotColor = "#3dc7eb";
        item.Progress = 25;
        ViewModel.NotifyStatsChanged();

        try
        {
            var outcome = await ProcessSingleFileAsync(item.FilePath);
            item.ConvertedPcdPath = outcome.ConvertedPcdPath;
            item.FitResult = outcome.Result;
            item.RawLabels = outcome.Labels;
            item.InferenceTimeMs = outcome.InferenceTimeMs;
            item.EngineHardware = outcome.EngineHardware;
            item.PointCount = outcome.TotalPoints.ToString("N0");
            item.RadiusDisplay = $"{UnitConverter.Format(outcome.Result.EstimatedRadius, DefaultUnit)} {DefaultUnit}";
            item.Status = "Done";
            item.StatusColor = "#6fe0a3";
            item.StatusBg = "#244CD18C";
            item.DotColor = "#6fe0a3";
            item.Progress = 100;
            BatchItemCompleted?.Invoke(this, (outcome.Result, outcome.TotalPoints, "AI + RANSAC"));
        }
        catch
        {
            item.Status = "Error";
            item.StatusColor = "#f5705a";
            item.StatusBg = "#24F5705A";
            item.DotColor = "#f5705a";
            item.RadiusDisplay = "fit failed";
            item.Progress = 100;
        }

        ViewModel.NotifyStatsChanged();
    }

    private static async Task<(PipeResult Result, int TotalPoints, string ConvertedPcdPath, int[] Labels, long InferenceTimeMs, string EngineHardware)> ProcessSingleFileAsync(string filePath)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string pcdPath = filePath;
        if (LidarConversionService.Instance.RequiresConversion(filePath))
        {
            var conv = await LidarConversionService.Instance.ConvertToPcdAsync(filePath);
            if (!conv.Success)
            {
                throw new InvalidOperationException(conv.ErrorMessage ?? "Conversion failed");
            }
            pcdPath = conv.ConvertedPcdPath;
        }

        var points = await Task.Run(() => PcdReader.Read(pcdPath));
        if (points.Count == 0)
        {
            throw new InvalidOperationException("No points found");
        }

        int[] labels;
        string hardware;
        List<Vector3> pointsToFit = points;
        try
        {
            labels = await DeepSegEngine.Instance.PredictLabelsAsync(points, cellSize: 0.5f, maxPoints: 2048);
            hardware = DeepSegEngine.Instance.UsedDirectML ? "DirectML GPU" : "CPU Multi-Thread";
            var filtered = new List<Vector3>(points.Count);
            for (int i = 0; i < points.Count; i++)
            {
                if (labels[i] == 1) filtered.Add(points[i]);
            }
            if (filtered.Count >= 100)
            {
                pointsToFit = filtered;
            }
        }
        catch
        {
            labels = new int[points.Count];
            Array.Fill(labels, 1);
            hardware = "CPU Fallback";
            pointsToFit = points;
        }

        var fitResult = await Task.Run(() => CylinderFitter.Fit(pointsToFit, Path.GetFileName(filePath)));
        sw.Stop();
        return (fitResult, points.Count, pcdPath, labels, sw.ElapsedMilliseconds, hardware);
    }
}
