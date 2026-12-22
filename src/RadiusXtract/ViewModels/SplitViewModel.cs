// SPDX-License-Identifier: BSD-3-Clause

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RadiusXtract.Models;
using System;
using System.Collections.ObjectModel;

namespace RadiusXtract.ViewModels;

public partial class SplitViewModel : ObservableObject
{
    // State: empty, idle, splitting, ready
    [ObservableProperty] private string _splitState = "empty";
    [ObservableProperty] private string _activeFileName = "No file loaded";
    [ObservableProperty] private string _statusMessage = "Load a point cloud, then click Pipe Identification to detect pipes.";
    [ObservableProperty] private int _splitProgress;
    [ObservableProperty] private bool _hideClutter;
    [ObservableProperty] private double _pointSize = 1.0;
    [ObservableProperty] private bool _showGrid = true;
    [ObservableProperty] private bool _autoRotate = true;
    [ObservableProperty] private bool _showAxisGizmo = true;
    [ObservableProperty] private bool _loadFullDensity;
    [ObservableProperty] private bool _swapMouseButtons;
    [ObservableProperty] private string _middleDragAction = "pan";
    [ObservableProperty] private bool _invertZoom;

    [ObservableProperty] private int _totalPoints;
    [ObservableProperty] private int _pipePointsCount;
    [ObservableProperty] private int _clutterPointsCount;
    [ObservableProperty] private int _aiPipePointsCount;
    [ObservableProperty] private long _aiInferenceMs;
    [ObservableProperty] private int _detectedPipeCount;
    [ObservableProperty] private long _splitTimeMs;
    [ObservableProperty] private PipeCluster? _selectedCluster;

    public ObservableCollection<PipeCluster> Clusters { get; } = new();

    public bool IsEmpty => SplitState == "empty";
    public bool IsSplitting => SplitState == "splitting";
    public bool IsIdentified => SplitState == "ready";
    public bool HasPointCloud => TotalPoints > 0;
    public bool HasClusters => Clusters.Count > 0;
    public bool CanSplit => HasPointCloud && !IsSplitting && !IsIdentified;
    public bool CanInspectSelected => SelectedCluster != null && !IsSplitting;

    public string TotalPointsDisplay => TotalPoints > 0 ? TotalPoints.ToString("N0") : "0";
    public string DetectedPipeCountDisplay => DetectedPipeCount.ToString();
    public string SplitTimeDisplay => $"{SplitTimeMs:N0} ms";
    public string SelectedClusterTitle => SelectedCluster != null
        ? $"{SelectedCluster.DisplayName} · {SelectedCluster.PointCountDisplay}"
        : "Click a pipe in 3D or select from the list";
    public string PointSizeLabel => PointSize.ToString("F1");

    public event EventHandler<string>? FileLoaded;
    public event EventHandler? SplitRequested;
    public event EventHandler? InspectRequested;

    partial void OnSplitStateChanged(string value)
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsSplitting));
        OnPropertyChanged(nameof(IsIdentified));
        OnPropertyChanged(nameof(CanSplit));
        OnPropertyChanged(nameof(CanInspectSelected));
    }

    partial void OnTotalPointsChanged(int value)
    {
        OnPropertyChanged(nameof(HasPointCloud));
        OnPropertyChanged(nameof(CanSplit));
        OnPropertyChanged(nameof(TotalPointsDisplay));
    }

    partial void OnDetectedPipeCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasClusters));
        OnPropertyChanged(nameof(DetectedPipeCountDisplay));
    }

    partial void OnSplitTimeMsChanged(long value)
    {
        OnPropertyChanged(nameof(SplitTimeDisplay));
    }

    partial void OnSelectedClusterChanged(PipeCluster? value)
    {
        OnPropertyChanged(nameof(CanInspectSelected));
        OnPropertyChanged(nameof(SelectedClusterTitle));
    }

    partial void OnPointSizeChanged(double value)
    {
        OnPropertyChanged(nameof(PointSizeLabel));
    }

    public void LoadFile(string filePath)
    {
        ResetWorkspace();
        ActiveFileName = System.IO.Path.GetFileName(filePath);
        SplitState = "idle";
        FileLoaded?.Invoke(this, filePath);
    }

    public void ResetWorkspace()
    {
        Clusters.Clear();
        SelectedCluster = null;
        ActiveFileName = "No file loaded";
        TotalPoints = 0;
        PipePointsCount = 0;
        ClutterPointsCount = 0;
        AiPipePointsCount = 0;
        AiInferenceMs = 0;
        DetectedPipeCount = 0;
        SplitTimeMs = 0;
        SplitProgress = 0;
        HideClutter = false;
        ShowGrid = true;
        StatusMessage = "Load a point cloud, then click Pipe Identification to detect pipes.";
        SplitState = "empty";
    }

    [RelayCommand]
    private void RunSplit()
    {
        if (!CanSplit) return;
        SplitRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void InspectSelected()
    {
        if (!CanInspectSelected) return;
        InspectRequested?.Invoke(this, EventArgs.Empty);
    }
}
