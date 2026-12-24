// SPDX-License-Identifier: BSD-4-Clause

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using RadiusXtract.Models;

namespace RadiusXtract.Helpers;

/// <summary>
/// Splits a multi-pipe point cloud into individually selectable pipe clusters using
/// 3D voxel connected components, planar obstacle stripping, bounded iterative RANSAC peeling,
/// and cylindrical-quality validation.
/// </summary>
public static class PipeSplitter
{
    private const float VoxelSize = 0.025f; // 25 mm grid for 26-neighbor connectivity
    private const float MinClusterExtent = 0.12f; // 12 cm minimum spatial span
    private const float PlaneTolerance = 0.015f; // 15 mm slab for walls/floors/tabletops
    private const float PeelRadialTolerance = 0.012f; // 12 mm
    private const float AxialBinSize = 0.03f; // 30 mm axial slice
    private const int MaxPeelsPerComponent = 15;

    private static readonly string[] ClusterPalette =
    {
        "#3dc7eb", // Cyan
        "#6fe0a3", // Mint Green
        "#f5b754", // Amber
        "#f5705a", // Coral
        "#a78bfa", // Violet
        "#38bdf8", // Sky Blue
        "#fb7185", // Rose
        "#facc15", // Yellow
        "#2dd4bf", // Teal
        "#fb923c", // Orange
        "#c084fc", // Purple
        "#4ade80", // Green
        "#60a5fa", // Blue
        "#f472b6", // Pink
        "#a3e635", // Lime
        "#e879f9"  // Magenta
    };

    private sealed class CandidateSegment
    {
        public required List<int> GlobalIndices { get; init; }
        public Vector3 Axis { get; init; }
        public Vector3 Center { get; init; }
        public float Radius { get; init; }
        public float Length { get; init; }
        public double Confidence { get; init; }
        public float MinAx { get; init; }
        public float MaxAx { get; init; }
    }

    /// <summary>
    /// Runs PointNet++ ONNX segmentation followed by multi-pipe geometric clustering,
    /// residual recovery, and RANSAC cylinder fitting.
    /// </summary>
    public static async Task<PipeSplitResult> SplitWithDeepSegAsync(
        IReadOnlyList<Vector3> points,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (points == null || points.Count == 0)
        {
            return new PipeSplitResult();
        }

        var aiSw = Stopwatch.StartNew();
        var aiProgress = progress == null
            ? null
            : new Progress<double>(p => progress.Report(Math.Clamp(p, 0.0, 1.0) * 0.70));

        int[] aiLabels = await DeepSegEngine.Instance.PredictLabelsAsync(
            points,
            cellSize: 0.5f,
            maxPoints: 2048,
            progress: aiProgress,
            cancellationToken: cancellationToken);
        aiSw.Stop();

        int aiPipeCount = 0;
        for (int i = 0; i < aiLabels.Length; i++)
        {
            if (aiLabels[i] == 1) aiPipeCount++;
        }

        progress?.Report(0.75);
        var result = await Task.Run(() => Split(points, aiLabels), cancellationToken);
        progress?.Report(1.0);

        return new PipeSplitResult
        {
            Clusters = result.Clusters,
            PointClusterIds = result.PointClusterIds,
            PipePointsCount = result.PipePointsCount,
            ClutterPointsCount = result.ClutterPointsCount,
            AiPipePointsCount = aiPipeCount,
            AiInferenceMs = aiSw.ElapsedMilliseconds,
            UsedDeepLearning = true,
            ElapsedMs = aiSw.ElapsedMilliseconds + result.ElapsedMs
        };
    }

    public static PipeSplitResult Split(IReadOnlyList<Vector3> points, int[]? aiPipeLabels = null)
    {
        var sw = Stopwatch.StartNew();
        if (points == null || points.Count == 0)
        {
            return new PipeSplitResult();
        }

        int n = points.Count;
        int minPipePoints = Math.Clamp(n / 400, 80, 180);

        var rawSegments = new List<CandidateSegment>();
        if (aiPipeLabels != null && aiPipeLabels.Length == n)
        {
            var aiIndices = new List<int>(n / 2);
            for (int i = 0; i < n; i++)
            {
                if (aiPipeLabels[i] == 1) aiIndices.Add(i);
            }

            if (aiIndices.Count >= minPipePoints)
            {
                ExtractSegmentsFromIndices(points, aiIndices, minPipePoints, rawSegments);
            }

            // Mark points already belonging to AI-detected cylinders (plus nearby surface inliers)
            // so the residual geometric pass recovers any pipes missed by PointNet++ without duplicating.
            var assigned = new bool[n];
            foreach (var seg in rawSegments)
            {
                foreach (int gi in seg.GlobalIndices)
                {
                    assigned[gi] = true;
                }
            }

            if (rawSegments.Count > 0)
            {
                for (int i = 0; i < n; i++)
                {
                    if (assigned[i]) continue;
                    Vector3 p = points[i];
                    foreach (var seg in rawSegments)
                    {
                        Vector3 d = p - seg.Center;
                        float ax = Vector3.Dot(d, seg.Axis);
                        if (ax < seg.MinAx - 0.03f || ax > seg.MaxAx + 0.03f) continue;

                        float distAxis = Vector3.Cross(d, seg.Axis).Length();
                        float radialErr = MathF.Abs(distAxis - seg.Radius);
                        if (radialErr <= 0.015f)
                        {
                            assigned[i] = true;
                            if (radialErr <= CylinderFitter.PhysicalTolerance)
                            {
                                seg.GlobalIndices.Add(i);
                            }
                            break;
                        }
                    }
                }
            }

            var residualIndices = new List<int>(n);
            for (int i = 0; i < n; i++)
            {
                if (!assigned[i]) residualIndices.Add(i);
            }

            if (residualIndices.Count >= minPipePoints)
            {
                ExtractSegmentsFromIndices(points, residualIndices, minPipePoints, rawSegments);
            }
        }
        else
        {
            var allIndices = new List<int>(n);
            for (int i = 0; i < n; i++) allIndices.Add(i);
            ExtractSegmentsFromIndices(points, allIndices, minPipePoints, rawSegments);
        }

        // Stage 3: Merge collinear fragments split by occlusion/clamps
        List<CandidateSegment> merged = MergeCollinearSegments(rawSegments);

        // Sort largest clusters first
        merged.Sort((a, b) => b.GlobalIndices.Count.CompareTo(a.GlobalIndices.Count));

        int[] pointClusterIds = new int[n];
        var clusters = new List<PipeCluster>(merged.Count);
        int pipePointTotal = 0;

        for (int idx = 0; idx < merged.Count; idx++)
        {
            var seg = merged[idx];
            int clusterId = idx + 1;
            int[] ptIndices = seg.GlobalIndices.Distinct().ToArray();

            Vector3 sum = Vector3.Zero;
            Vector3 bMin = new(float.MaxValue);
            Vector3 bMax = new(float.MinValue);

            foreach (int gi in ptIndices)
            {
                pointClusterIds[gi] = clusterId;
                var p = points[gi];
                sum += p;
                bMin = Vector3.Min(bMin, p);
                bMax = Vector3.Max(bMax, p);
            }

            pipePointTotal += ptIndices.Length;
            Vector3 centroid = ptIndices.Length > 0 ? sum / ptIndices.Length : Vector3.Zero;

            clusters.Add(new PipeCluster
            {
                ClusterId = clusterId,
                PointIndices = ptIndices,
                Centroid = centroid,
                Center = seg.Center,
                Axis = seg.Axis,
                BoundsMin = bMin,
                BoundsMax = bMax,
                ApproxRadiusMeters = seg.Radius,
                ApproxLengthMeters = seg.Length,
                ApproxConfidence = seg.Confidence,
                ColorHex = ClusterPalette[idx % ClusterPalette.Length]
            });
        }

        sw.Stop();
        return new PipeSplitResult
        {
            Clusters = clusters,
            PointClusterIds = pointClusterIds,
            PipePointsCount = pipePointTotal,
            ClutterPointsCount = Math.Max(0, n - pipePointTotal),
            ElapsedMs = sw.ElapsedMilliseconds
        };
    }

    private static void ExtractSegmentsFromIndices(
        IReadOnlyList<Vector3> points,
        List<int> sourceIndices,
        int minPipePoints,
        List<CandidateSegment> rawSegments)
    {
        List<List<int>> components = BuildVoxelComponents(points, sourceIndices, VoxelSize);
        foreach (var comp in components)
        {
            if (comp.Count < minPipePoints) continue;
            if (GetMaxExtent(points, comp) < MinClusterExtent) continue;

            var compPoints = GatherPoints(points, comp);
            var fit = CylinderFitter.Fit(compPoints, "comp");
            if (IsValidPipeFit(compPoints, fit, minPipePoints))
            {
                AddSegmentFromFit(comp, fit, rawSegments);
                continue;
            }

            if (comp.Count >= Math.Max(300, minPipePoints * 2))
            {
                int minPlanePts = Math.Max(350, comp.Count / 16);
                var nonPlanar = StripDominantPlanes(points, comp, PlaneTolerance, minPlanePts);
                if (nonPlanar.Count < minPipePoints) continue;

                var subComps = BuildVoxelComponents(points, nonPlanar, VoxelSize);
                foreach (var sc in subComps)
                {
                    if (sc.Count < minPipePoints) continue;
                    if (GetMaxExtent(points, sc) < MinClusterExtent) continue;

                    var scPoints = GatherPoints(points, sc);
                    var scFit = CylinderFitter.Fit(scPoints, "sub");
                    if (IsValidPipeFit(scPoints, scFit, minPipePoints))
                    {
                        AddSegmentFromFit(sc, scFit, rawSegments);
                    }
                    else if (sc.Count >= Math.Max(300, minPipePoints * 2))
                    {
                        PeelComponent(points, sc, minPipePoints, rawSegments);
                    }
                }
            }
        }
    }
    // Assign each loaded point to its nearest preview sample within 35 mm.
    // Background samples participate so adjacent surfaces retain their own labels.
    public static List<Vector3> ExtractDenseCluster(List<Vector3> raw, List<Vector3> preview,
        PipeSplitResult split, int clusterId)
    {
        const float cell = 0.035f;
        static (int X, int Y, int Z) CellOf(Vector3 p) =>
            ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell));

        var cells = new Dictionary<(int, int, int), List<int>>();
        for (int i = 0; i < preview.Count; i++)
        {
            var key = CellOf(preview[i]);
            if (!cells.TryGetValue(key, out var indices)) cells[key] = indices = new List<int>();
            indices.Add(i);
        }
        var selected = new List<Vector3>();
        foreach (var p in raw)
        {
            var (x, y, z) = CellOf(p);
            float best = cell * cell;
            int nearest = -1;
            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dz = -1; dz <= 1; dz++)
            {
                if (!cells.TryGetValue((x + dx, y + dy, z + dz), out var indices)) continue;
                foreach (int index in indices)
                {
                    float distance = Vector3.DistanceSquared(p, preview[index]);
                    if (distance < best || (distance == best && (nearest < 0 || index < nearest)))
                    {
                        best = distance;
                        nearest = index;
                    }
                }
            }
            if (nearest >= 0 && split.PointClusterIds[nearest] == clusterId) selected.Add(p);
        }
        return selected.Count >= 20 ? selected : ExtractIsolatedPoints(preview, split, clusterId);
    }


    /// <summary>
    /// Isolates points belonging strictly to a single selected pipe cluster.
    /// </summary>
    public static List<Vector3> ExtractIsolatedPoints(
        IReadOnlyList<Vector3> allPoints,
        PipeSplitResult splitResult,
        int clusterId)
    {
        var cluster = splitResult.Clusters.FirstOrDefault(c => c.ClusterId == clusterId);
        if (cluster == null) return new List<Vector3>();

        var isolated = new List<Vector3>(cluster.PointIndices.Length);
        foreach (int idx in cluster.PointIndices)
        {
            if ((uint)idx < (uint)allPoints.Count)
            {
                isolated.Add(allPoints[idx]);
            }
        }
        return isolated;
    }

    private static bool IsValidPipeFit(IReadOnlyList<Vector3> pts, PipeResult fit, int minPipePoints)
    {
        int clusterCount = pts.Count;
        if (fit.InlierPoints < minPipePoints) return false;
        double inlierRatio = fit.InlierPoints / (double)Math.Max(1, clusterCount);
        double relRms = fit.RmsError / Math.Max(0.015, fit.EstimatedRadius);

        // Reject square table legs / box edges / sphere slices (high RMS or low fit confidence)
        if (inlierRatio < 0.55 || fit.Confidence < 82.0 || fit.RmsError > 0.0028 || relRms > 0.08)
            return false;

        if (fit.Length < Math.Max(0.15, fit.EstimatedRadius * 2.4))
            return false;

        // Check 2D cross-section roundness & angular arc coverage perpendicular to axis to reject flat wall strips
        Vector3 axis = new((float)fit.AxisX, (float)fit.AxisY, (float)fit.AxisZ);
        if (axis.LengthSquared() < 1e-6f) return false;
        axis = Vector3.Normalize(axis);

        Vector3 refVec = MathF.Abs(axis.Z) < 0.85f ? Vector3.UnitZ : Vector3.UnitX;
        Vector3 u = Vector3.Normalize(Vector3.Cross(axis, refVec));
        Vector3 v = Vector3.Cross(axis, u);
        Vector3 center = new((float)fit.CenterX, (float)fit.CenterY, (float)fit.CenterZ);

        double sumU = 0, sumV = 0, sumUU = 0, sumUV = 0, sumVV = 0;
        var bins = new bool[36];
        int inCnt = 0;
        float r = (float)fit.EstimatedRadius;

        foreach (var p in pts)
        {
            Vector3 d = p - center;
            float pu = Vector3.Dot(d, u);
            float pv = Vector3.Dot(d, v);
            float dist = MathF.Sqrt(pu * pu + pv * pv);
            if (MathF.Abs(dist - r) > 0.012f) continue;

            sumU += pu; sumV += pv;
            sumUU += pu * pu; sumUV += pu * pv; sumVV += pv * pv;
            inCnt++;

            float ang = MathF.Atan2(pv, pu);
            int b = (int)MathF.Floor((ang + MathF.PI) / (2f * MathF.PI) * 36f) % 36;
            if (b < 0) b += 36;
            bins[b] = true;
        }

        if (inCnt < minPipePoints) return false;
        int activeBins = 0;
        for (int b = 0; b < 36; b++) if (bins[b]) activeBins++;
        if (activeBins / 36.0 < 0.25) return false;

        double meanU = sumU / inCnt;
        double meanV = sumV / inCnt;
        double cuu = sumUU / inCnt - meanU * meanU;
        double cvv = sumVV / inCnt - meanV * meanV;
        double cuv = sumUV / inCnt - meanU * meanV;

        double trace = cuu + cvv;
        double det = cuu * cvv - cuv * cuv;
        double disc = Math.Sqrt(Math.Max(0.0, trace * trace * 0.25 - det));
        double eigMax = trace * 0.5 + disc;
        double eigMin = trace * 0.5 - disc;
        if (eigMax <= 1e-8 || (eigMin / eigMax) < 0.06) return false;

        return true;
    }

    private static void AddSegmentFromFit(List<int> indices, PipeResult fit, List<CandidateSegment> output)
    {
        Vector3 axis = new((float)fit.AxisX, (float)fit.AxisY, (float)fit.AxisZ);
        axis = axis.LengthSquared() > 1e-6f ? Vector3.Normalize(axis) : Vector3.UnitZ;
        float halfLen = (float)fit.Length * 0.5f;

        output.Add(new CandidateSegment
        {
            GlobalIndices = new List<int>(indices),
            Axis = axis,
            Center = new Vector3((float)fit.CenterX, (float)fit.CenterY, (float)fit.CenterZ),
            Radius = (float)fit.EstimatedRadius,
            Length = (float)fit.Length,
            Confidence = fit.Confidence,
            MinAx = -halfLen,
            MaxAx = halfLen
        });
    }

    private static List<int> StripDominantPlanes(
        IReadOnlyList<Vector3> points,
        List<int> indices,
        float planeTol,
        int minPlanePts)
    {
        var remaining = new List<int>(indices);
        var rng = new Random(42);

        for (int pIter = 0; pIter < 14 && remaining.Count >= minPlanePts; pIter++)
        {
            int bestCount = 0;
            Vector3 bestN = Vector3.UnitZ;
            float bestD = 0f;

            int step = Math.Max(1, remaining.Count / 2500);
            for (int t = 0; t < 200; t++)
            {
                int i1 = remaining[rng.Next(remaining.Count)];
                int i2 = remaining[rng.Next(remaining.Count)];
                int i3 = remaining[rng.Next(remaining.Count)];
                if (i1 == i2 || i2 == i3 || i1 == i3) continue;

                Vector3 n = Vector3.Cross(points[i2] - points[i1], points[i3] - points[i1]);
                float len = n.Length();
                if (len < 1e-5f) continue;
                n /= len;
                float d = -Vector3.Dot(n, points[i1]);

                int cnt = 0;
                for (int k = 0; k < remaining.Count; k += step)
                {
                    if (MathF.Abs(Vector3.Dot(n, points[remaining[k]]) + d) <= planeTol)
                        cnt++;
                }

                int estCount = cnt * step;
                if (estCount > bestCount)
                {
                    bestCount = estCount;
                    bestN = n;
                    bestD = d;
                }
            }

            if (bestCount < minPlanePts) break;

            var next = new List<int>(remaining.Count);
            foreach (int idx in remaining)
            {
                if (MathF.Abs(Vector3.Dot(bestN, points[idx]) + bestD) > planeTol)
                {
                    next.Add(idx);
                }
            }
            remaining = next;
        }

        return remaining;
    }

    private static void PeelComponent(
        IReadOnlyList<Vector3> allPoints,
        List<int> componentIndices,
        int minPipePoints,
        List<CandidateSegment> output)
    {
        var remaining = new List<int>(componentIndices);

        for (int peel = 0; peel < MaxPeelsPerComponent && remaining.Count >= minPipePoints; peel++)
        {
            var subPoints = GatherPoints(allPoints, remaining);
            var fit = CylinderFitter.Fit(subPoints, $"peel_{peel}");
            if (!fit.HasFit) break;
            Vector3 axis = new((float)fit.AxisX, (float)fit.AxisY, (float)fit.AxisZ);
            axis = axis.LengthSquared() > 1e-6f ? Vector3.Normalize(axis) : Vector3.UnitZ;

            Vector3 center = new((float)fit.CenterX, (float)fit.CenterY, (float)fit.CenterZ);
            float radius = (float)fit.EstimatedRadius;

            var radialInlierSlots = new List<(int Slot, float AxProj)>(remaining.Count);
            for (int i = 0; i < remaining.Count; i++)
            {
                var d = subPoints[i] - center;
                float distAxis = Vector3.Cross(d, axis).Length();
                if (MathF.Abs(distAxis - radius) <= PeelRadialTolerance)
                {
                    radialInlierSlots.Add((i, Vector3.Dot(d, axis)));
                }
            }

            if (radialInlierSlots.Count < minPipePoints) break;

            GetDominantAxialSpan(radialInlierSlots, out float segMin, out float segMax);
            float segMinPad = segMin - 0.02f;
            float segMaxPad = segMax + 0.02f;

            var inlierMask = new bool[remaining.Count];
            var segmentGlobalIndices = new List<int>(radialInlierSlots.Count);
            foreach (var (slot, axProj) in radialInlierSlots)
            {
                if (axProj >= segMinPad && axProj <= segMaxPad)
                {
                    inlierMask[slot] = true;
                    segmentGlobalIndices.Add(remaining[slot]);
                }
            }

            if (segmentGlobalIndices.Count < minPipePoints) break;

            // Validate the peeled segment on its own points so clutter blobs aren't emitted
            var segPts = GatherPoints(allPoints, segmentGlobalIndices);
            var segFit = CylinderFitter.Fit(segPts, $"seg_{peel}");
            if (!IsValidPipeFit(segPts, segFit, minPipePoints))
            {
                break;
            }

            AddSegmentFromFit(segmentGlobalIndices, segFit, output);

            var nextRemaining = new List<int>(remaining.Count - segmentGlobalIndices.Count);
            for (int i = 0; i < remaining.Count; i++)
            {
                if (!inlierMask[i]) nextRemaining.Add(remaining[i]);
            }

            remaining = nextRemaining;
        }
    }

    private static List<List<int>> BuildVoxelComponents(IReadOnlyList<Vector3> points, List<int> indices, float voxelSize)
    {
        float invVoxel = 1.0f / voxelSize;
        var grid = new Dictionary<(int X, int Y, int Z), List<int>>(indices.Count / 4 + 16);

        foreach (int idx in indices)
        {
            var p = points[idx];
            var key = (
                (int)MathF.Floor(p.X * invVoxel),
                (int)MathF.Floor(p.Y * invVoxel),
                (int)MathF.Floor(p.Z * invVoxel));

            if (!grid.TryGetValue(key, out var list))
            {
                list = new List<int>(8);
                grid[key] = list;
            }
            list.Add(idx);
        }

        var visited = new HashSet<(int X, int Y, int Z)>(grid.Count);
        var queue = new Queue<(int X, int Y, int Z)>();
        var components = new List<List<int>>();

        foreach (var startKey in grid.Keys)
        {
            if (!visited.Add(startKey)) continue;

            var comp = new List<int>();
            queue.Enqueue(startKey);

            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                comp.AddRange(grid[cur]);

                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dz = -1; dz <= 1; dz++)
                        {
                            if (dx == 0 && dy == 0 && dz == 0) continue;
                            var nb = (cur.X + dx, cur.Y + dy, cur.Z + dz);
                            if (grid.ContainsKey(nb) && visited.Add(nb))
                            {
                                queue.Enqueue(nb);
                            }
                        }
                    }
                }
            }

            components.Add(comp);
        }

        return components;
    }

    private static void GetDominantAxialSpan(
        List<(int Slot, float AxProj)> inliers,
        out float segMin,
        out float segMax)
    {
        float minP = float.MaxValue, maxP = float.MinValue;
        foreach (var (_, ax) in inliers)
        {
            if (ax < minP) minP = ax;
            if (ax > maxP) maxP = ax;
        }

        int binCount = Math.Max(1, (int)MathF.Ceiling((maxP - minP) / AxialBinSize) + 1);
        var bins = new int[binCount];
        foreach (var (_, ax) in inliers)
        {
            int b = Math.Clamp((int)MathF.Floor((ax - minP) / AxialBinSize), 0, binCount - 1);
            bins[b]++;
        }

        int peakBin = 0;
        for (int b = 1; b < binCount; b++)
        {
            if (bins[b] > bins[peakBin]) peakBin = b;
        }

        int left = peakBin;
        while (left > 0)
        {
            if (bins[left - 1] > 0) left--;
            else if (left > 1 && bins[left - 2] > 0) left -= 2;
            else break;
        }

        int right = peakBin;
        while (right < binCount - 1)
        {
            if (bins[right + 1] > 0) right++;
            else if (right < binCount - 2 && bins[right + 2] > 0) right += 2;
            else break;
        }

        segMin = minP + left * AxialBinSize;
        segMax = minP + (right + 1) * AxialBinSize;
    }

    private static List<CandidateSegment> MergeCollinearSegments(List<CandidateSegment> segments)
    {
        if (segments.Count <= 1) return segments;

        var merged = new List<CandidateSegment>(segments.Count);
        var consumed = new bool[segments.Count];

        for (int i = 0; i < segments.Count; i++)
        {
            if (consumed[i]) continue;
            var cur = segments[i];
            consumed[i] = true;

            bool changed;
            do
            {
                changed = false;
                for (int j = 0; j < segments.Count; j++)
                {
                    if (consumed[j]) continue;
                    var other = segments[j];

                    float dot = MathF.Abs(Vector3.Dot(cur.Axis, other.Axis));
                    if (dot < 0.985f) continue;

                    if (MathF.Abs(cur.Radius - other.Radius) > 0.008f) continue;

                    Vector3 diff = other.Center - cur.Center;
                    float perpDist = Vector3.Cross(diff, cur.Axis).Length();
                    if (perpDist > 0.015f) continue;

                    float cProj = Vector3.Dot(diff, cur.Axis);
                    float oMin = cProj - other.Length * 0.5f;
                    float oMax = cProj + other.Length * 0.5f;
                    float cMin = -cur.Length * 0.5f;
                    float cMax = cur.Length * 0.5f;

                    float gap = MathF.Max(0f, MathF.Max(oMin - cMax, cMin - oMax));
                    if (gap > 0.25f) continue;

                    var combinedIndices = new List<int>(cur.GlobalIndices.Count + other.GlobalIndices.Count);
                    combinedIndices.AddRange(cur.GlobalIndices);
                    combinedIndices.AddRange(other.GlobalIndices);

                    float newMin = MathF.Min(cMin, oMin);
                    float newMax = MathF.Max(cMax, oMax);
                    Vector3 newCenter = cur.Center + cur.Axis * (0.5f * (newMin + newMax));

                    cur = new CandidateSegment
                    {
                        GlobalIndices = combinedIndices,
                        Axis = cur.Axis,
                        Center = newCenter,
                        Radius = 0.5f * (cur.Radius + other.Radius),
                        Length = MathF.Max(0.01f, newMax - newMin),
                        Confidence = Math.Max(cur.Confidence, other.Confidence),
                        MinAx = newMin,
                        MaxAx = newMax
                    };
                    consumed[j] = true;
                    changed = true;
                }
            } while (changed);

            merged.Add(cur);
        }

        return merged;
    }

    private static List<Vector3> GatherPoints(IReadOnlyList<Vector3> allPoints, List<int> indices)
    {
        var list = new List<Vector3>(indices.Count);
        foreach (int idx in indices) list.Add(allPoints[idx]);
        return list;
    }

    private static float GetMaxExtent(IReadOnlyList<Vector3> points, List<int> indices)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (int i in indices)
        {
            var p = points[i];
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        Vector3 span = max - min;
        return MathF.Max(span.X, MathF.Max(span.Y, span.Z));
    }
}
