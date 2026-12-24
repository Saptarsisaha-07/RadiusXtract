// SPDX-License-Identifier: BSD-4-Clause

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace RadiusXtract.Helpers;

public sealed class DeepSegEngine : IDisposable
{
    private static readonly Lazy<DeepSegEngine> _instance = new(() => new DeepSegEngine());
    public static DeepSegEngine Instance => _instance.Value;

    private InferenceSession? _session;
    private readonly object _lock = new();
    private volatile bool _isInitialized;
    public bool IsInitialized => _isInitialized;

    private DeepSegEngine()
    {
    }

    private static string? ResolveDefaultModelPath()
    {
        string? dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
        {
            string candidate = Path.Combine(dir, "Assets", "Models", "pointnet2_ssg.onnx");
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
            string srcCandidate = Path.Combine(dir, "src", "RadiusXtract", "Assets", "Models", "pointnet2_ssg.onnx");
            if (File.Exists(srcCandidate))
            {
                return Path.GetFullPath(srcCandidate);
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        return null;
    }

    /// <summary>
    /// Initializes the ONNX Runtime session using multi-threaded CPU execution.
    /// </summary>
    public void Initialize(string? modelPath = null)
    {
        lock (_lock)
        {
            if (_isInitialized && _session != null) return;

            modelPath ??= ResolveDefaultModelPath();
            if (modelPath == null || !File.Exists(modelPath))
            {
                string expected = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Models", "pointnet2_ssg.onnx");
                throw new FileNotFoundException($"PointNet++ ONNX model not found at '{modelPath ?? expected}'. Please ensure the model is exported to Assets/Models/pointnet2_ssg.onnx.");
            }

            // High-performance CPU with parallel worker threads for PointNet++ SetAbstraction
            using var cpuOptions = new SessionOptions();
            cpuOptions.GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL;
            cpuOptions.IntraOpNumThreads = Math.Max(2, Environment.ProcessorCount / 2);
            _session = new InferenceSession(modelPath, cpuOptions);
            _isInitialized = true;
        }
    }

    /// <summary>
    /// Predicts pointwise binary labels for a 3D point cloud:
    /// 0 = Background / Structural Clutter
    /// 1 = Pipe Surface
    /// </summary>
    public async Task<int[]> PredictLabelsAsync(
        IReadOnlyList<Vector3> points,
        float cellSize = 0.5f,
        int maxPoints = 2048,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (points == null || points.Count == 0)
            return Array.Empty<int>();

        if (!_isInitialized)
        {
            Initialize();
        }

        const int maxDirectSegPoints = 50_000;
        if (points.Count > maxDirectSegPoints)
        {
            int step = (int)Math.Ceiling(points.Count / (double)maxDirectSegPoints);
            var samplePoints = new List<Vector3>((points.Count / step) + 1);
            for (int i = 0; i < points.Count; i += step)
            {
                samplePoints.Add(points[i]);
            }

            int[] sampleLabels = await PredictLabelsAsync(samplePoints, cellSize, maxPoints, progress, cancellationToken);
            return await Task.Run(() => ProjectLabelsBySpatialCell(points, samplePoints, sampleLabels, cellSize), cancellationToken);
        }

        return await Task.Run(() =>
        {
            int n = points.Count;
            int[] labels = new int[n];

            // 1. Compute bounding box origin
            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                var p = points[i];
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Z < minZ) minZ = p.Z;
            }
            Vector3 origin = new(minX, minY, minZ);

            // 2. Partition into 3D spatial cells of size cellSize (0.5m)
            var cellIndices = new Dictionary<(long X, long Y, long Z), List<int>>();
            for (int i = 0; i < n; i++)
            {
                var rel = points[i] - origin;
                long cx = (long)Math.Floor(rel.X / cellSize);
                long cy = (long)Math.Floor(rel.Y / cellSize);
                long cz = (long)Math.Floor(rel.Z / cellSize);
                var key = (cx, cy, cz);

                if (!cellIndices.TryGetValue(key, out var list))
                {
                    list = new List<int>();
                    cellIndices[key] = list;
                }
                list.Add(i);
            }

            var cellList = cellIndices.Values.ToList();
            int totalCells = cellList.Count;
            int processedCells = 0;

            // 3. Process each spatial cell
            foreach (var indices in cellList)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int m = indices.Count;
                if (m < 20)
                {
                    processedCells++;
                    progress?.Report((double)processedCells / totalCells);
                    continue;
                }

                // Compute cell centroid
                Vector3 centroid = Vector3.Zero;
                for (int j = 0; j < m; j++)
                {
                    centroid += points[indices[j]];
                }
                centroid /= m;

                // Compute max Euclidean distance from centroid (scale)
                float maxDist = 0f;
                for (int j = 0; j < m; j++)
                {
                    float dist = Vector3.Distance(points[indices[j]], centroid);
                    if (dist > maxDist) maxDist = dist;
                }
                float scale = Math.Max(maxDist, 1e-6f);

                // Process cell points in chunks of maxPoints (2048)
                for (int start = 0; start < m; start += maxPoints)
                {
                    int chunkSize = Math.Min(maxPoints, m - start);

                    // Allocate fresh tensor buffer per chunk to guarantee clean memory bindings
                    float[] chunkBuffer = new float[1 * maxPoints * 3];
                    for (int k = 0; k < maxPoints; k++)
                    {
                        int srcIndex = indices[start + (k % chunkSize)];
                        var norm = (points[srcIndex] - centroid) / scale;

                        chunkBuffer[k * 3 + 0] = norm.X;
                        chunkBuffer[k * 3 + 1] = norm.Y;
                        chunkBuffer[k * 3 + 2] = norm.Z;
                    }

                    var tensor = new DenseTensor<float>(chunkBuffer, new[] { 1, maxPoints, 3 });
                    var inputs = new List<NamedOnnxValue>
                    {
                        NamedOnnxValue.CreateFromTensor("points", tensor)
                    };

                    using var outputs = _session!.Run(inputs);
                    var outputTensor = outputs.First().AsTensor<float>();

                    // Extract predictions: class 1 = pipe, class 0 = clutter
                    for (int k = 0; k < chunkSize; k++)
                    {
                        float logit0 = outputTensor[0, k, 0];
                        float logit1 = outputTensor[0, k, 1];
                        int origIndex = indices[start + k];
                        labels[origIndex] = (logit1 > logit0) ? 1 : 0;
                    }
                }

                processedCells++;
                progress?.Report((double)processedCells / totalCells);
            }

            return labels;
        }, cancellationToken);
    }

    private static int[] ProjectLabelsBySpatialCell(
        IReadOnlyList<Vector3> allPoints,
        IReadOnlyList<Vector3> samplePoints,
        int[] sampleLabels,
        float cellSize)
    {
        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
        for (int i = 0; i < allPoints.Count; i++)
        {
            var p = allPoints[i];
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Z < minZ) minZ = p.Z;
        }
        Vector3 origin = new(minX, minY, minZ);

        var cellVotes = new Dictionary<(long X, long Y, long Z), int>();
        for (int i = 0; i < samplePoints.Count && i < sampleLabels.Length; i++)
        {
            var rel = samplePoints[i] - origin;
            var key = ((long)Math.Floor(rel.X / cellSize), (long)Math.Floor(rel.Y / cellSize), (long)Math.Floor(rel.Z / cellSize));
            cellVotes.TryGetValue(key, out int vote);
            cellVotes[key] = vote + (sampleLabels[i] == 1 ? 1 : -1);
        }

        int[] projected = new int[allPoints.Count];
        for (int i = 0; i < allPoints.Count; i++)
        {
            var rel = allPoints[i] - origin;
            var key = ((long)Math.Floor(rel.X / cellSize), (long)Math.Floor(rel.Y / cellSize), (long)Math.Floor(rel.Z / cellSize));
            projected[i] = (cellVotes.TryGetValue(key, out int vote) && vote > 0) ? 1 : 0;
        }
        return projected;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _session?.Dispose();
            _session = null;
            _isInitialized = false;
        }
    }
}
