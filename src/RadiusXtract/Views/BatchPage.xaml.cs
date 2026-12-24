// SPDX-License-Identifier: BSD-4-Clause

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
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.UI;

namespace RadiusXtract.Views;

public sealed partial class BatchPage : UserControl
{
    public BatchViewModel ViewModel { get; } = new();
    public string DefaultUnit { get; set; } = "mm";

    private CancellationTokenSource? _batchCts;

    public event EventHandler<(PipeResult Result, int TotalPoints, string Method, string FilePath)>? BatchItemCompleted;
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
            if (item.PipeResults.Count > 0)
            {
                item.RadiusDisplay = FormatRadiusDisplay(item.PipeResults, DefaultUnit);
            }

        }
    }

    private static string FormatRadiusDisplay(IReadOnlyList<PipeResult> results, string unit)
    {
        if (results.Count > 1)
        {
            double minR = results.Min(r => r.EstimatedRadius);
            double maxR = results.Max(r => r.EstimatedRadius);
            return $"{UnitConverter.Format(minR, unit)}–{UnitConverter.Format(maxR, unit)} {unit}";
        }
        return $"{UnitConverter.Format(results[0].EstimatedRadius, unit)} {unit}";
    }

    private void OnInspectItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is BatchFileItem item && item.CanInspect)
        {
            InspectItemRequested?.Invoke(this, item);
        }
    }

    private async void OnReplaceItemClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsProcessing) return;
        if (sender is not FrameworkElement fe || fe.DataContext is not BatchFileItem item) return;

        var file = await PointCloudPickerHelper.PickSingleScanAsync();
        if (file == null) return;

        if (ViewModel.Files.Any(f => !ReferenceEquals(f, item) && string.Equals(f.FilePath, file.Path, StringComparison.OrdinalIgnoreCase)))
            return;

        item.ReplaceWithFile(file.Path);
        ViewModel.NotifyStatsChanged();
    }

    private void OnRemoveItemClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsProcessing) return;
        if (sender is FrameworkElement fe && fe.DataContext is BatchFileItem item)
        {
            ViewModel.Files.Remove(item);
        }
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsProcessing) return;
        ViewModel.Files.Clear();
    }

    public void AddFilesDialog() => OnAddFilesClick(this, new RoutedEventArgs());

    private async void OnAddFilesClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsProcessing) return;

        var files = await PointCloudPickerHelper.PickMultipleScansAsync();
        if (files.Count == 0) return;

        AddFilePathsToQueue(files.Select(f => f.Path));
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = e.DataView.Contains(StandardDataFormats.StorageItems) && !ViewModel.IsProcessing
            ? DataPackageOperation.Copy
            : DataPackageOperation.None;
        if (e.AcceptedOperation == DataPackageOperation.Copy)
        {
            e.DragUIOverride.Caption = "Add scans to batch queue";
            e.DragUIOverride.IsCaptionVisible = true;
            e.DragUIOverride.IsContentVisible = true;
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (ViewModel.IsProcessing || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        if (items == null || items.Count == 0) return;

        var paths = items
            .OfType<StorageFile>()
            .Select(f => f.Path)
            .Where(p => LidarConversionService.Instance.IsSupportedFormat(p));

        AddFilePathsToQueue(paths);
    }

    private void AddFilePathsToQueue(IEnumerable<string> paths)
    {
        bool addedAny = false;
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (ViewModel.Files.Any(f => string.Equals(f.FilePath, path, StringComparison.OrdinalIgnoreCase)))
                continue;

            ViewModel.Files.Add(new BatchFileItem
            {
                FilePath = path,
                FileName = Path.GetFileName(path),
                PointCount = "-",
                PipeCountDisplay = "-",
                Status = "Queued",
                RadiusDisplay = "-",
                CanModify = !ViewModel.IsProcessing
            });
            addedAny = true;
        }

        if (addedAny)
        {
            ViewModel.NotifyStatsChanged();
        }
    }

    private void OnStopBatchClick(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.IsProcessing || _batchCts == null) return;
        ViewModel.IsCancelling = true;
        _batchCts.Cancel();
    }

    private async void OnStartBatchClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsProcessing) return;

        var queued = ViewModel.Files.Where(f => f.Status is "Queued" or "Error").ToList();
        if (queued.Count == 0) return;

        bool? useParallel = await PromptProcessingModeAsync(queued.Count);
        if (useParallel == null) return;

        foreach (var item in queued)
        {
            if (item.Status == "Error")
            {
                item.ResetToQueued();
            }
        }
        ViewModel.NotifyStatsChanged();

        _batchCts = new CancellationTokenSource();
        CancellationToken ct = _batchCts.Token;
        ViewModel.IsCancelling = false;
        ViewModel.IsProcessing = true;

        try
        {
            await Task.Run(() => DeepSegEngine.Instance.Initialize(), ct);

            if (useParallel.Value)
            {
                await RunBatchParallelAsync(queued, ct);
            }
            else
            {
                foreach (var item in queued)
                {
                    if (ct.IsCancellationRequested) break;
                    await ProcessItemOnQueueAsync(item, ct);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Remaining items stay Queued
        }
        finally
        {
            _batchCts?.Dispose();
            _batchCts = null;
            ViewModel.IsCancelling = false;
            ViewModel.IsProcessing = false;
            ViewModel.NotifyStatsChanged();
        }
    }

    private async Task<bool?> PromptProcessingModeAsync(int fileCount)
    {
        var (sequentialCard, sequentialRadio) = CreateModeOptionCard(
            "Sequential",
            "One file at a time · Lower CPU & memory usage",
            isChecked: true);

        var (parallelCard, parallelRadio) = CreateModeOptionCard(
            "Parallel",
            "Multiple files at once · Faster completion",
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
                    Text = $"{fileCount} {(fileCount == 1 ? "file" : "files")} queued:",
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
            Title = "Batch processing mode",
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

    private async Task RunBatchParallelAsync(List<BatchFileItem> queued, CancellationToken ct)
    {
        int maxConcurrency = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
        using var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency);

        var tasks = queued.Select(async item =>
        {
            try
            {
                await gate.WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                if (!ct.IsCancellationRequested)
                {
                    await ProcessItemOnQueueAsync(item, ct);
                }
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks);
    }

    private async Task ProcessItemOnQueueAsync(BatchFileItem item, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;

        item.Status = "Processing";
        item.PipeCountDisplay = "-";
        item.StatusColor = "#3dc7eb";
        item.StatusBg = "#243DC7EB";
        item.DotColor = "#3dc7eb";
        item.Progress = 25;
        ViewModel.NotifyStatsChanged();

        try
        {
            var outcome = await ProcessSingleFileAsync(item.FilePath, ct);
            ct.ThrowIfCancellationRequested();

            item.ConvertedPcdPath = outcome.ConvertedPcdPath;
            item.PipeResults = outcome.Results;
            item.PointCount = outcome.TotalPoints.ToString("N0");
            item.PipeCountDisplay = outcome.ClusterCount.ToString();
            item.RadiusDisplay = FormatRadiusDisplay(outcome.Results, DefaultUnit);

            item.Status = "Done";
            item.StatusColor = "#6fe0a3";
            item.StatusBg = "#244CD18C";
            item.DotColor = "#6fe0a3";
            item.Progress = 100;

            foreach (var res in outcome.Results)
            {
                BatchItemCompleted?.Invoke(this, (res, res.TotalPoints > 0 ? res.TotalPoints : outcome.TotalPoints, outcome.EngineMode, item.FilePath));
            }
        }
        catch (OperationCanceledException)
        {
            item.ResetToQueued();
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            item.ResetToQueued();
        }
        catch
        {
            item.Status = "Error";
            item.PipeCountDisplay = "-";
            item.StatusColor = "#f5705a";
            item.StatusBg = "#24F5705A";
            item.DotColor = "#f5705a";
            item.RadiusDisplay = "fit failed";
            item.Progress = 100;
        }

        ViewModel.NotifyStatsChanged();
    }

    private static async Task<(List<PipeResult> Results, int TotalPoints, string ConvertedPcdPath, string EngineMode, int ClusterCount)> ProcessSingleFileAsync(string filePath, CancellationToken ct)
    {
        string pcdPath = filePath;
        if (LidarConversionService.Instance.RequiresConversion(filePath))
        {
            var conv = await LidarConversionService.Instance.ConvertToPcdAsync(filePath, null, ct);
            ct.ThrowIfCancellationRequested();
            if (!conv.Success)
            {
                throw new InvalidOperationException(conv.ErrorMessage ?? "Conversion failed");
            }
            pcdPath = conv.ConvertedPcdPath;
        }

        ct.ThrowIfCancellationRequested();
        var (points, totalFilePoints) = await Task.Run(() =>
        {
            var sample = PcdReader.Read(pcdPath, PcdReader.DefaultMaxLoadPoints, out int count);
            return (sample, count);
        }, ct);
        if (points.Count == 0)
        {
            throw new InvalidOperationException("No points found");
        }

        // Run PointNet++ ONNX segmentation + PipeSplitter multi-pipe clustering & RANSAC
        const int splitSampleLimit = 45_000;
        List<Vector3> splitSample = PcdReader.Downsample(points, splitSampleLimit);

        ct.ThrowIfCancellationRequested();
        var split = await PipeSplitter.SplitWithDeepSegAsync(splitSample, null, ct);
        string baseFileName = Path.GetFileName(filePath);
        var results = new List<PipeResult>();

        if (split.Clusters.Count > 0)
        {
            foreach (var cluster in split.Clusters)
            {
                ct.ThrowIfCancellationRequested();
                var iso = PipeSplitter.ExtractIsolatedPoints(splitSample, split, cluster.ClusterId);
                string labelName = split.Clusters.Count > 1 ? $"{baseFileName} · {cluster.DisplayName}" : baseFileName;
                var fit = await Task.Run(() => CylinderFitter.Fit(iso, labelName), ct);
                if (!fit.HasFit) throw new InvalidOperationException("No cylinder fit for the detected cluster.");
                results.Add(fit);
            }

            return (results, totalFilePoints, pcdPath, "PointNet++ + Clustering + RANSAC", split.Clusters.Count);
        }

        // Fallback if no distinct cluster met strict split rules
        ct.ThrowIfCancellationRequested();
        var fallbackFit = await Task.Run(() => CylinderFitter.Fit(points, baseFileName), ct);
        if (!fallbackFit.HasFit) throw new InvalidOperationException("No cylinder fit for this scan.");
        results.Add(fallbackFit);
        return (results, totalFilePoints, pcdPath, "PointNet++ + RANSAC Fallback", 0);
    }
}
