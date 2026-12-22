// SPDX-License-Identifier: BSD-3-Clause

using CommunityToolkit.Mvvm.ComponentModel;
using RadiusXtract.Helpers;
using RadiusXtract.Models;

namespace RadiusXtract.ViewModels;

public partial class EstimateViewModel : ObservableObject
{
    // State: empty, idle, estimating, result
    [ObservableProperty] private string _estimateState = "idle";
    [ObservableProperty] private string _selectedUnit = "mm";
    [ObservableProperty] private double _pointSize = 1.0;
    [ObservableProperty] private string _colorMode = "fit";
    [ObservableProperty] private bool _showOverlay = false;
    [ObservableProperty] private bool _showOutliers = false;
    [ObservableProperty] private bool _showGrid = true;
    [ObservableProperty] private bool _autoRotate = true;
    [ObservableProperty] private bool _showAxisGizmo = true;
    [ObservableProperty] private bool _loadFullDensity;
    [ObservableProperty] private bool _swapMouseButtons;
    [ObservableProperty] private string _middleDragAction = "pan";
    [ObservableProperty] private bool _invertZoom;
    [ObservableProperty] private int _estimateProgress;

    [ObservableProperty] private PipeResult _currentResult = new();

    // Fit measurements
    [ObservableProperty] private string _fitStatusMessage = "Ready";
    [ObservableProperty] private int _totalPoints;
    [ObservableProperty] private int _pipePointsCount;
    [ObservableProperty] private int _clutterPointsCount;
    [ObservableProperty] private double _fitTimeMs;

    public string RadiusDisplay => UnitConverter.Format(CurrentResult.EstimatedRadius, SelectedUnit);
    public string DiameterDisplay => UnitConverter.Format(CurrentResult.EstimatedRadius * 2, SelectedUnit);
    public string LengthDisplay => UnitConverter.Format(CurrentResult.Length, SelectedUnit,
        SelectedUnit == "m" ? 3 : 1);
    public string RmsDisplay => UnitConverter.Format(CurrentResult.RmsError, SelectedUnit,
        SelectedUnit == "m" ? 5 : SelectedUnit == "in" ? 4 : 2);
    public string ConfidenceDisplay => $"{CurrentResult.Confidence:F1}%";
    public double ConfidenceWidth => CurrentResult.Confidence;
    public string FitLabel => CurrentResult.Confidence >= 85 ? "Good fit" : CurrentResult.Confidence >= 60 ? "Moderate fit" : "Low confidence";
    public string FitColor => CurrentResult.Confidence >= 85 ? "#6fe0a3" : CurrentResult.Confidence >= 60 ? "#e6c84e" : "#f5705a";
    public string FitBg => CurrentResult.Confidence >= 85 ? "#1c3828" : CurrentResult.Confidence >= 60 ? "#24E6C84E" : "#24F5705A";
    public string PointSizeLabel => PointSize.ToString("F1");

    public string TotalPointsDisplay => TotalPoints > 0 ? TotalPoints.ToString("N0") : (CurrentResult.TotalPoints > 0 ? CurrentResult.TotalPoints.ToString("N0") : "0");
    public string PipePointsDisplay => PipePointsCount.ToString("N0");
    public string ClutterPointsDisplay => ClutterPointsCount.ToString("N0");
    public string InlierPointsDisplay => CurrentResult.InlierPoints > 0 ? CurrentResult.InlierPoints.ToString("N0") : "0";
    public string FitTimeDisplay => $"{FitTimeMs:F0} ms";
    public string SegregationSummary => TotalPoints > 0
        ? $"{PipePointsCount:N0} pipe ({PipePointsCount * 100.0 / Math.Max(1, TotalPoints):F1}%) · {ClutterPointsCount:N0} outliers"
        : "No points";
    public string AutoOrbitIconColor => AutoRotate ? "#3dc7eb" : "#8a929b";

    partial void OnAutoRotateChanged(bool value)
    {
        OnPropertyChanged(nameof(AutoOrbitIconColor));
    }

    public string AxisXDisplay => CurrentResult.AxisX.ToString("F3");
    public string AxisYDisplay => CurrentResult.AxisY.ToString("F3");
    public string AxisZDisplay => CurrentResult.AxisZ.ToString("F3");
    public string InclinationDisplay => $"{CurrentResult.Inclination:F1}°";

    partial void OnTotalPointsChanged(int value)
    {
        OnPropertyChanged(nameof(TotalPointsDisplay));
        OnPropertyChanged(nameof(SegregationSummary));
        OnPropertyChanged(nameof(HasPointCloud));
    }

    partial void OnPipePointsCountChanged(int value)
    {
        OnPropertyChanged(nameof(PipePointsDisplay));
        OnPropertyChanged(nameof(SegregationSummary));
    }

    partial void OnClutterPointsCountChanged(int value)
    {
        OnPropertyChanged(nameof(ClutterPointsDisplay));
        OnPropertyChanged(nameof(SegregationSummary));
    }

    partial void OnFitTimeMsChanged(double value)
    {
        OnPropertyChanged(nameof(FitTimeDisplay));
    }

    partial void OnCurrentResultChanged(PipeResult value)
    {
        OnPropertyChanged(nameof(RadiusDisplay));
        OnPropertyChanged(nameof(DiameterDisplay));
        OnPropertyChanged(nameof(LengthDisplay));
        OnPropertyChanged(nameof(RmsDisplay));
        OnPropertyChanged(nameof(ConfidenceDisplay));
        OnPropertyChanged(nameof(ConfidenceWidth));
        OnPropertyChanged(nameof(FitLabel));
        OnPropertyChanged(nameof(FitColor));
        OnPropertyChanged(nameof(FitBg));
        OnPropertyChanged(nameof(InlierPointsDisplay));
        OnPropertyChanged(nameof(TotalPointsDisplay));
        OnPropertyChanged(nameof(AxisXDisplay));
        OnPropertyChanged(nameof(AxisYDisplay));
        OnPropertyChanged(nameof(AxisZDisplay));
        OnPropertyChanged(nameof(InclinationDisplay));
    }

    public bool IsEmpty => EstimateState == "empty";
    public bool IsEstimating => EstimateState == "estimating";
    public bool HasPointCloud => TotalPoints > 0;
    public bool HasResult => EstimateState == "result";

    partial void OnSelectedUnitChanged(string value)
    {
        OnPropertyChanged(nameof(RadiusDisplay));
        OnPropertyChanged(nameof(DiameterDisplay));
        OnPropertyChanged(nameof(LengthDisplay));
        OnPropertyChanged(nameof(RmsDisplay));
    }

    partial void OnEstimateStateChanged(string value)
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsEstimating));
        OnPropertyChanged(nameof(HasResult));
    }

    partial void OnPointSizeChanged(double value)
    {
        OnPropertyChanged(nameof(PointSizeLabel));
    }

    // Added properties
    public string ActiveFileName { get; private set; } = "No file loaded";

    public void SetActiveFileName(string fileName)
    {
        ActiveFileName = fileName;
        OnPropertyChanged(nameof(ActiveFileName));
    }

    public string GetReportText()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("=== RadiusXtract Estimation Report ===");
        sb.AppendLine($"File: {ActiveFileName}");
        sb.AppendLine($"Date: {System.DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine("Engine: RANSAC cylinder fitting");
        sb.AppendLine();
        sb.AppendLine("--- Pipe Surface & Outlier Breakdown ---");
        sb.AppendLine($"Fit time: {FitTimeDisplay}");
        sb.AppendLine($"Total Points: {TotalPointsDisplay}");
        sb.AppendLine($"Pipe Surface Points: {PipePointsDisplay} ({PipePointsCount * 100.0 / Math.Max(1, TotalPoints):F1}%)");
        sb.AppendLine($"Outliers: {ClutterPointsDisplay}");
        sb.AppendLine();
        sb.AppendLine("--- Measurements ---");
        sb.AppendLine($"Estimated Radius: {RadiusDisplay} {SelectedUnit}");
        sb.AppendLine($"Diameter: {DiameterDisplay} {SelectedUnit}");
        sb.AppendLine($"Length / Extent: {LengthDisplay} {SelectedUnit}");
        sb.AppendLine();
        sb.AppendLine("--- Fit Quality ---");
        sb.AppendLine($"RMS Error: {RmsDisplay} {SelectedUnit}");
        sb.AppendLine($"Fit score (heuristic): {ConfidenceDisplay}");
        sb.AppendLine($"Inlier Points: {CurrentResult.InlierPoints:N0} / {CurrentResult.TotalPoints:N0}");
        sb.AppendLine();
        sb.AppendLine("--- Orientation ---");
        sb.AppendLine($"Axis Vector: X={CurrentResult.AxisX:F3}, Y={CurrentResult.AxisY:F3}, Z={CurrentResult.AxisZ:F3}");
        sb.AppendLine($"Inclination: {CurrentResult.Inclination:F1}°");
        return sb.ToString();
    }
}
