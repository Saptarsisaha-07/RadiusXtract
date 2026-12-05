using System.Collections.Generic;
using System.Numerics;

namespace RadiusXtract.Models;

public sealed class HomeWorkspaceSnapshot
{
    public string? FilePath { get; init; }
    public string ActiveFileName { get; init; } = "No file loaded";
    public string EstimateState { get; init; } = "idle";
    public List<Vector3>? RawPoints { get; init; }
    public int[]? RawLabels { get; init; }
    public List<Vector3>? CachedPoints { get; init; }
    public int[]? CachedLabels { get; init; }
    public PipeResult? CachedResult { get; init; }
    public PipeResult ViewModelResult { get; init; } = new();
    public int TotalPoints { get; init; }
    public int PipePointsCount { get; init; }
    public int ClutterPointsCount { get; init; }
    public double AiInferenceTimeMs { get; init; }
    public string EngineHardware { get; init; } = "DirectML GPU";
    public string AiStatusMessage { get; init; } = "Ready";
    public string ColorMode { get; init; } = "ai";
    public double PointSize { get; init; } = 1.0;
    public bool ShowOverlay { get; init; }
    public bool ShowOutliers { get; init; }
    public bool ShowGrid { get; init; }

    public bool HasPointCloud => TotalPoints > 0 && CachedPoints != null && CachedPoints.Count > 0;
}
