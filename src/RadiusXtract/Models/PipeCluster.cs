// SPDX-License-Identifier: BSD-4-Clause

using System;
using System.Collections.Generic;
using System.Numerics;

namespace RadiusXtract.Models;

/// <summary>
/// Represents an isolated candidate pipe cluster extracted from a multi-pipe point cloud.
/// </summary>
public sealed class PipeCluster
{
    public int ClusterId { get; init; }
    public string DisplayName => $"Pipe #{ClusterId}";
    public int[] PointIndices { get; init; } = Array.Empty<int>();
    public int PointCount => PointIndices.Length;
    public Vector3 Centroid { get; init; }
    public Vector3 Center { get; init; }
    public Vector3 Axis { get; init; } = Vector3.UnitZ;
    public Vector3 BoundsMin { get; init; }
    public Vector3 BoundsMax { get; init; }
    public double ApproxRadiusMeters { get; init; }
    public double ApproxLengthMeters { get; init; }
    public double ApproxConfidence { get; init; }
    public string ColorHex { get; init; } = "#3dc7eb";

    public string PointCountDisplay => $"{PointCount:N0} pts";

    public string ApproxDiameterMmDisplay => ApproxRadiusMeters > 0
        ? $"~{ApproxRadiusMeters * 2000.0:F1} mm dia"
        : "Candidate cluster";

    public string ApproxLengthDisplay => ApproxLengthMeters > 0
        ? $"{ApproxLengthMeters:F2} m"
        : "-";
}

/// <summary>
/// Full result of splitting a multi-pipe point cloud into selectable pipe clusters.
/// </summary>
public sealed class PipeSplitResult
{
    public IReadOnlyList<PipeCluster> Clusters { get; init; } = Array.Empty<PipeCluster>();
    public int[] PointClusterIds { get; init; } = Array.Empty<int>();
    public int PipePointsCount { get; init; }
    public int ClutterPointsCount { get; init; }
    public int AiPipePointsCount { get; init; }
    public long AiInferenceMs { get; init; }
    public bool UsedDeepLearning { get; init; }
    public long ElapsedMs { get; init; }
}
