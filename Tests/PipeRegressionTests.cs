// SPDX-License-Identifier: BSD-3-Clause

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using RadiusXtract.Helpers;
using Xunit;
using Xunit.Abstractions;

namespace RadiusXtract.Tests;

public class PipeRegressionTests
{
    private readonly ITestOutputHelper _output;

    public PipeRegressionTests(ITestOutputHelper output)
    {
        _output = output;
    }
    private static string ResolveVerificationDir()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            string benchmarks = Path.Combine(dir, "VerificationData", "Benchmarks");
            if (Directory.Exists(benchmarks))
            {
                return benchmarks;
            }

            string candidate = Path.Combine(dir, "VerificationData");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate VerificationData directory.");
    }

    private static List<double> ReadGroundTruthRadiiMm(string csvFileName)
    {
        string path = Path.Combine(ResolveVerificationDir(), csvFileName);
        var radii = new List<double>();
        foreach (string line in File.ReadLines(path).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            string[] cols = line.Split(',');
            if (cols.Length > 1 && double.TryParse(cols[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double rMm))
            {
                radii.Add(rMm);
            }
        }
        radii.Sort();
        return radii;
    }

    private static List<Vector3> ReadSampledPcd(string pcdFileName, int maxPoints = 45_000)
    {
        string path = Path.Combine(ResolveVerificationDir(), pcdFileName);
        return PcdReader.Downsample(PcdReader.Read(path), maxPoints);
    }

    [Fact]
    public void HalfCutSinglePipe_FitsWithinTolerance()
    {
        string pcd = "01_single_pipe_HALF-CUT_R43.7mm_D87.4mm_no_obstacles.pcd";
        var expected = ReadGroundTruthRadiiMm("01_single_pipe_HALF-CUT_R43.7mm_D87.4mm_no_obstacles_ground_truth.csv");
        var pts = ReadSampledPcd(pcd);

        var split = PipeSplitter.Split(pts);
        Assert.Single(split.Clusters);

        var iso = PipeSplitter.ExtractIsolatedPoints(pts, split, split.Clusters[0].ClusterId);
        var fit = CylinderFitter.Fit(iso, pcd);
        double actualMm = fit.EstimatedRadius * 1000.0;

        Assert.InRange(actualMm, expected[0] - 1.5, expected[0] + 1.5);
    }

    [Fact]
    public void ClutteredSinglePipe_StripsObstaclesAndFitsAccurateRadius()
    {
        string pcd = "02_single_pipe_R27.3mm_D54.6mm_with_wall_floor_table_box_sphere.pcd";
        var expected = ReadGroundTruthRadiiMm("02_single_pipe_R27.3mm_D54.6mm_with_wall_floor_table_box_sphere_ground_truth.csv");
        var pts = ReadSampledPcd(pcd);

        var split = PipeSplitter.Split(pts);
        Assert.Single(split.Clusters);

        var iso = PipeSplitter.ExtractIsolatedPoints(pts, split, split.Clusters[0].ClusterId);
        var fit = CylinderFitter.Fit(iso, pcd);
        double actualMm = fit.EstimatedRadius * 1000.0;

        Assert.InRange(actualMm, expected[0] - 1.5, expected[0] + 1.5);
    }

    [Fact]
    public void SinglePipeWithWall_StripsWallAndFitsAccurateRadius()
    {
        string pcd = "07_single_pipe_R61.8mm_D123.6mm_with_wall_only.pcd";
        var expected = ReadGroundTruthRadiiMm("07_single_pipe_R61.8mm_D123.6mm_with_wall_only_ground_truth.csv");
        var pts = ReadSampledPcd(pcd);

        var split = PipeSplitter.Split(pts);
        Assert.Single(split.Clusters);

        var iso = PipeSplitter.ExtractIsolatedPoints(pts, split, split.Clusters[0].ClusterId);
        var fit = CylinderFitter.Fit(iso, pcd);
        double actualMm = fit.EstimatedRadius * 1000.0;

        Assert.InRange(actualMm, expected[0] - 1.5, expected[0] + 1.5);
    }

    [Theory]
    [InlineData("03_5pipes_R18.6_33.4_47.9_66.2_104.5mm_no_obstacles.pcd", "03_5pipes_R18.6_33.4_47.9_66.2_104.5mm_no_obstacles_ground_truth.csv")]
    [InlineData("04_5pipes_R24.3_41.7_58.9_77.4_118.6mm_with_wall_floor_table_box_sphere.pcd", "04_5pipes_R24.3_41.7_58.9_77.4_118.6mm_with_wall_floor_table_box_sphere_ground_truth.csv")]
    [InlineData("05_15pipes_Rrange19.8-124.2mm_no_obstacles.pcd", "05_15pipes_Rrange19.8-124.2mm_no_obstacles_ground_truth.csv")]
    [InlineData("06_15pipes_Rrange19.8-124.2mm_with_wall_floor_table_box_sphere.pcd", "06_15pipes_Rrange19.8-124.2mm_with_wall_floor_table_box_sphere_ground_truth.csv")]
    public void MultiPipeScenes_SegregateAndRecoverAllRadii(string pcdName, string csvName)
    {
        var expected = ReadGroundTruthRadiiMm(csvName);
        var pts = ReadSampledPcd(pcdName);

        var split = PipeSplitter.Split(pts);
        Assert.Equal(expected.Count, split.Clusters.Count);

        var actualRadii = new List<double>();
        foreach (var cluster in split.Clusters)
        {
            var iso = PipeSplitter.ExtractIsolatedPoints(pts, split, cluster.ClusterId);
            var fit = CylinderFitter.Fit(iso, $"{pcdName} · {cluster.DisplayName}");
            actualRadii.Add(fit.EstimatedRadius * 1000.0);
        }
        actualRadii.Sort();

        for (int i = 0; i < expected.Count; i++)
        {
            Assert.InRange(actualRadii[i], expected[i] - 2.0, expected[i] + 2.0);
        }
    }

    [Fact]
    public void AsciiPcd_MultiValueFieldBeforeCoordinatesUsesCorrectColumns()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "FIELDS normal x y z\nSIZE 4 4 4 4\nTYPE F F F F\nCOUNT 3 1 1 1\nPOINTS 1\nDATA ascii\n0 0 1 3 4 5\n");
            Assert.Equal(new Vector3(3, 4, 5), Assert.Single(PcdReader.Read(path)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DenseCluster_KeepsNeighboringPipeAndBackgroundSeparate()
    {
        var preview = Enumerable.Range(0, 24)
            .SelectMany(i => new[] { new Vector3(0, i * 0.02f, 0), new Vector3(0.012f, i * 0.02f, 0), new Vector3(0.024f, i * 0.02f, 0) })
            .ToList();
        var split = new RadiusXtract.Models.PipeSplitResult
        {
            PointClusterIds = Enumerable.Range(0, preview.Count).Select(i => (i % 3 + 1) % 3).ToArray()
        };
        var raw = preview.Select(p => p + new Vector3(0.001f, 0, 0)).ToList();
        var selected = PipeSplitter.ExtractDenseCluster(raw, preview, split, 1);
        Assert.Equal(raw.Where((_, i) => i % 3 == 0), selected);
    }

    [Fact]
    public void ReturnedCylinder_ReproducesSurfaceLabelsRmsAndAxialExtent()
    {
        var points = ReadSampledPcd("01_single_pipe_HALF-CUT_R43.7mm_D87.4mm_no_obstacles.pcd");
        var labels = new int[points.Count];
        var fit = CylinderFitter.Fit(points, "half-pipe", labels);
        Assert.True(fit.HasFit);
        var axis = new Vector3((float)fit.AxisX, (float)fit.AxisY, (float)fit.AxisZ);
        var center = new Vector3((float)fit.CenterX, (float)fit.CenterY, (float)fit.CenterZ);
        var residuals = new List<double>();
        var positions = new List<float>();
        for (int i = 0; i < points.Count; i++)
        {
            var offset = points[i] - center;
            double error = Vector3.Cross(offset, axis).Length() - fit.EstimatedRadius;
            Assert.Equal(Math.Abs(error) <= CylinderFitter.PhysicalTolerance ? 1 : 0, labels[i]);
            if (labels[i] == 0) continue;
            residuals.Add(error * error);
            positions.Add(Vector3.Dot(offset, axis));
        }
        Assert.Equal(residuals.Count, fit.InlierPoints);
        Assert.InRange(Math.Abs(Math.Sqrt(residuals.Average()) - fit.RmsError), 0, 1e-6);
        Assert.InRange(Math.Abs(positions.Max() - positions.Min() - fit.Length), 0, 1e-6);
    }

    [Fact]
    public void CoincidentPoints_DoNotProduceAMeasuredRadius()
    {
        var points = Enumerable.Repeat(Vector3.Zero, 64).ToList();
        var result = CylinderFitter.Fit(points, "degenerate.pcd");
        Assert.False(result.HasFit);
        Assert.Equal(0d, result.EstimatedRadius);
    }

    [Fact]
    public void UnitConverter_FormatsMillimetersMetersAndInches()
    {
        Assert.Equal("150.00", UnitConverter.Format(0.150, "mm"));
        Assert.Equal("0.1500", UnitConverter.Format(0.150, "m"));
        Assert.Equal("5.906", UnitConverter.Format(0.150, "in"));
    }

    [Fact]
    public void Downsample_PreservesBoundsAndAlignedLabels()
    {
        var pts = new List<Vector3>(100);
        var labels = new int[100];
        for (int i = 0; i < 100; i++)
        {
            pts.Add(new Vector3(i, 0, 0));
            labels[i] = i % 2;
        }

        var (sampledPts, sampledLbls) = PcdReader.Downsample(pts, labels, 25);
        Assert.InRange(sampledPts.Count, 1, 25);
        Assert.NotNull(sampledLbls);
        Assert.Equal(sampledPts.Count, sampledLbls!.Length);
        for (int i = 0; i < sampledPts.Count; i++)
        {
            Assert.Equal(((int)sampledPts[i].X) % 2, sampledLbls[i]);
        }
    }

    [Theory]
    [InlineData("01_single_pipe_HALF-CUT_R43.7mm_D87.4mm_no_obstacles.pcd", "01_single_pipe_HALF-CUT_R43.7mm_D87.4mm_no_obstacles_ground_truth.csv", 1.5)]
    [InlineData("02_single_pipe_R27.3mm_D54.6mm_with_wall_floor_table_box_sphere.pcd", "02_single_pipe_R27.3mm_D54.6mm_with_wall_floor_table_box_sphere_ground_truth.csv", 1.5)]
    [InlineData("03_5pipes_R18.6_33.4_47.9_66.2_104.5mm_no_obstacles.pcd", "03_5pipes_R18.6_33.4_47.9_66.2_104.5mm_no_obstacles_ground_truth.csv", 2.0)]
    [InlineData("04_5pipes_R24.3_41.7_58.9_77.4_118.6mm_with_wall_floor_table_box_sphere.pcd", "04_5pipes_R24.3_41.7_58.9_77.4_118.6mm_with_wall_floor_table_box_sphere_ground_truth.csv", 2.0)]
    [InlineData("05_15pipes_Rrange19.8-124.2mm_no_obstacles.pcd", "05_15pipes_Rrange19.8-124.2mm_no_obstacles_ground_truth.csv", 2.0)]
    [InlineData("06_15pipes_Rrange19.8-124.2mm_with_wall_floor_table_box_sphere.pcd", "06_15pipes_Rrange19.8-124.2mm_with_wall_floor_table_box_sphere_ground_truth.csv", 2.0)]
    [InlineData("07_single_pipe_R61.8mm_D123.6mm_with_wall_only.pcd", "07_single_pipe_R61.8mm_D123.6mm_with_wall_only_ground_truth.csv", 1.5)]
    public async Task PointNetPlusPlus_HybridSplitAndRansac_MatchesGroundTruth(string pcdName, string csvName, double tolMm)
    {
        var expected = ReadGroundTruthRadiiMm(csvName);
        var pts = ReadSampledPcd(pcdName);

        var split = await PipeSplitter.SplitWithDeepSegAsync(pts);
        Assert.True(split.UsedDeepLearning);
        var actualRadii = new List<double>();
        foreach (var c in split.Clusters)
        {
            var iso = PipeSplitter.ExtractIsolatedPoints(pts, split, c.ClusterId);
            var fit = CylinderFitter.Fit(iso, $"{pcdName} · {c.DisplayName}");
            Assert.True(fit.HasFit);
            actualRadii.Add(fit.EstimatedRadius * 1000.0);
        }
        actualRadii.Sort();

        _output.WriteLine($"{pcdName}: total={pts.Count}, aiPipe={split.AiPipePointsCount} ({split.AiInferenceMs} ms), clusters={split.Clusters.Count}/{expected.Count}, radii=[{string.Join(", ", actualRadii.Select(r => r.ToString("F1", CultureInfo.InvariantCulture)))}]");
        Assert.Equal(expected.Count, split.Clusters.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.InRange(actualRadii[i], expected[i] - tolMm, expected[i] + tolMm);
        }
    }
}
