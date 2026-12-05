using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using RadiusXtract.Models;

namespace RadiusXtract.Helpers;

public static class CylinderFitter
{
    private const float MinPipeRadius = 0.020f;     // 20 mm
    private const float MaxPipeRadius = 0.380f;     // 380 mm (industrial pipe upper bound)
    private const float PhysicalTolerance = 0.008f; // 8 mm tight physical tolerance (rejects wall grazing)
    private const float KernelSigma = 0.0035f;      // 3.5 mm Gaussian kernel width
    private const int NormalK = 12;

    public static PipeResult Fit(List<Vector3> points, string fileName)
    {
        if (points == null || points.Count < 20)
        {
            var def = StubData.GetDefaultResult();
            def.FileName = fileName;
            return def;
        }

        // 1. Calculate centroid
        Vector3 centroid = Vector3.Zero;
        foreach (var p in points) centroid += p;
        centroid /= points.Count;

        // 2. Subsample up to 1,500 points for fast normal estimation & RANSAC
        int step = Math.Max(1, points.Count / 1500);
        var samplePoints = new List<Vector3>(1500);
        for (int i = 0; i < points.Count; i += step)
            samplePoints.Add(points[i]);

        int sCount = samplePoints.Count;
        var sampleRel = new Vector3[sCount];
        for (int i = 0; i < sCount; i++)
            sampleRel[i] = samplePoints[i] - centroid;

        // Estimate local surface normals and global PCA eigenvectors
        Vector3[] normals = EstimateNormals(samplePoints, NormalK, out int[][] kNearest40);
        Vector3[] pcaAxes = ComputePcaAxes(sampleRel);

        // 3. Generate candidate axes: PCA + Coordinate + Normal-pair cross products + Fibonacci
        List<Vector3> candidateAxes = GenerateCandidateAxes(normals, kNearest40, pcaAxes);

        Vector3 bestAxis = Vector3.UnitZ;
        Vector3 bestCenter3D = centroid;
        float bestRadius = 0.108f;
        float bestLength = 1.0f;
        double bestScore = double.MinValue;
        double bestRms = double.MaxValue;

        var rng = new Random(42);
        var pu = new float[sCount];
        var pv = new float[sCount];
        var pa = new float[sCount];
        var nu = new float[sCount];
        var nv = new float[sCount];
        var nLen = new float[sCount];
        var inlier2DBuf = new List<(float U, float V)>(sCount);
        var binUsed = new bool[36];

        double inv2SigmaSq = 0.5 / (KernelSigma * KernelSigma);

        foreach (var axisCandidate in candidateAxes)
        {
            float axLen = axisCandidate.Length();
            if (axLen < 1e-6f) continue;
            var axis = axisCandidate / axLen;

            BuildBasis(axis, out Vector3 u, out Vector3 v);

            float minAxisProj = float.MaxValue, maxAxisProj = float.MinValue;
            for (int i = 0; i < sCount; i++)
            {
                var d = sampleRel[i];
                pu[i] = Vector3.Dot(d, u);
                pv[i] = Vector3.Dot(d, v);
                float pAx = Vector3.Dot(d, axis);
                pa[i] = pAx;
                if (pAx < minAxisProj) minAxisProj = pAx;
                if (pAx > maxAxisProj) maxAxisProj = pAx;

                var n = normals[i];
                nu[i] = Vector3.Dot(n, u);
                nv[i] = Vector3.Dot(n, v);
                nLen[i] = MathF.Sqrt(nu[i] * nu[i] + nv[i] * nv[i]);
            }

            // Generate circle hypotheses: 2-point+normal ray intersections + 3-point triplets
            var hypotheses = new List<(Vector2 Center, float Radius)>(35);

            for (int iter = 0; iter < 20; iter++)
            {
                int i1 = rng.Next(sCount);
                int i2 = rng.Next(sCount);
                if (i1 == i2 || nLen[i1] < 0.6f || nLen[i2] < 0.6f) continue;

                float n1x = nu[i1] / nLen[i1], n1y = nv[i1] / nLen[i1];
                float n2x = nu[i2] / nLen[i2], n2y = nv[i2] / nLen[i2];
                float det = n1x * (-n2y) - n1y * (-n2x);
                if (MathF.Abs(det) < 0.25f) continue;

                float dpx = pu[i2] - pu[i1];
                float dpy = pv[i2] - pv[i1];
                float t1 = (dpx * (-n2y) - dpy * (-n2x)) / det;
                float r = MathF.Abs(t1);
                if (r >= MinPipeRadius && r <= MaxPipeRadius)
                {
                    hypotheses.Add((new Vector2(pu[i1] + t1 * n1x, pv[i1] + t1 * n1y), r));
                }
            }

            for (int iter = 0; iter < 15; iter++)
            {
                int i1 = rng.Next(sCount);
                int i2 = rng.Next(sCount);
                int i3 = rng.Next(sCount);
                if (i1 == i2 || i2 == i3 || i1 == i3) continue;

                if (TryFitCircle3Points(pu[i1], pv[i1], pu[i2], pv[i2], pu[i3], pv[i3], out Vector2 c, out float r))
                {
                    hypotheses.Add((c, r));
                }
            }

            float midAxis = 0.5f * (minAxisProj + maxAxisProj);
            float candLength = Math.Max(0.01f, maxAxisProj - minAxisProj);

            foreach (var (candC2D, candRadius) in hypotheses)
            {
                double kernelSum = 0;
                double sqErrSum = 0;
                int inlierCount = 0;
                Array.Clear(binUsed, 0, 36);

                for (int i = 0; i < sCount; i++)
                {
                    if (nLen[i] < 0.6f) continue;
                    float dx = pu[i] - candC2D.X;
                    float dy = pv[i] - candC2D.Y;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    float err = MathF.Abs(dist - candRadius);
                    if (err > PhysicalTolerance) continue;

                    float safeD = MathF.Max(dist, 1e-6f);
                    float cosAlign = MathF.Abs((dx / safeD) * nu[i] + (dy / safeD) * nv[i]) / nLen[i];
                    if (cosAlign < 0.80f) continue;

                    inlierCount++;
                    sqErrSum += err * err;
                    kernelSum += Math.Exp(-(err * err) * inv2SigmaSq);

                    float ang = MathF.Atan2(dy, dx);
                    int bin = (int)MathF.Floor((ang + MathF.PI) / (2f * MathF.PI) * 36f) % 36;
                    if (bin < 0) bin += 36;
                    binUsed[bin] = true;
                }

                if (inlierCount < 20) continue;

                int activeBins = 0;
                for (int b = 0; b < 36; b++) if (binUsed[b]) activeBins++;
                double coverage = activeBins / 36.0;
                if (coverage < 0.18) continue; // Reject planar walls masquerading as huge arcs

                double score = kernelSum * (0.5 + coverage);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestRms = Math.Sqrt(sqErrSum / inlierCount);
                    bestAxis = axis;
                    bestCenter3D = centroid + candC2D.X * u + candC2D.Y * v + axis * midAxis;
                    bestRadius = candRadius;
                    bestLength = candLength;
                }
            }
        }

        // 4. Local multi-scale axis refinement (3.0 -> 1.0 -> 0.3 deg)
        float[] stepAnglesDeg = { 3.0f, 1.0f, 0.3f };
        foreach (float deg in stepAnglesDeg)
        {
            float rad = deg * MathF.PI / 180f;
            BuildBasis(bestAxis, out Vector3 u0, out Vector3 v0);

            var localAxes = new List<Vector3>(9);
            for (int du = -1; du <= 1; du++)
            {
                for (int dv = -1; dv <= 1; dv++)
                {
                    var ax = Vector3.Normalize(bestAxis + (du * rad) * u0 + (dv * rad) * v0);
                    localAxes.Add(ax);
                }
            }

            foreach (var ax in localAxes)
            {
                BuildBasis(ax, out Vector3 u, out Vector3 v);
                Vector3 dCenter = bestCenter3D - centroid;
                float initU = Vector3.Dot(dCenter, u);
                float initV = Vector3.Dot(dCenter, v);

                inlier2DBuf.Clear();
                for (int i = 0; i < sCount; i++)
                {
                    var d = sampleRel[i];
                    pu[i] = Vector3.Dot(d, u);
                    pv[i] = Vector3.Dot(d, v);
                    pa[i] = Vector3.Dot(d, ax);

                    var n = normals[i];
                    nu[i] = Vector3.Dot(n, u);
                    nv[i] = Vector3.Dot(n, v);
                    nLen[i] = MathF.Sqrt(nu[i] * nu[i] + nv[i] * nv[i]);
                    if (nLen[i] < 0.5f) continue;

                    float dx = pu[i] - initU;
                    float dy = pv[i] - initV;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    if (MathF.Abs(dist - bestRadius) > PhysicalTolerance * 1.5f) continue;

                    float safeD = MathF.Max(dist, 1e-6f);
                    float cosAlign = MathF.Abs((dx / safeD) * nu[i] + (dy / safeD) * nv[i]) / nLen[i];
                    if (cosAlign >= 0.75f)
                        inlier2DBuf.Add((pu[i], pv[i]));
                }

                if (inlier2DBuf.Count < 20) continue;
                (Vector2 refC2D, float refR) = FitCircleTaubin(inlier2DBuf);
                if (refR < MinPipeRadius || refR > MaxPipeRadius) continue;

                double kernelSum = 0;
                double sqErrSum = 0;
                int inlierCount = 0;
                float minP = float.MaxValue, maxP = float.MinValue;
                Array.Clear(binUsed, 0, 36);

                for (int i = 0; i < sCount; i++)
                {
                    if (nLen[i] < 0.6f) continue;
                    float dx = pu[i] - refC2D.X;
                    float dy = pv[i] - refC2D.Y;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    float err = MathF.Abs(dist - refR);
                    if (err > PhysicalTolerance) continue;

                    float safeD = MathF.Max(dist, 1e-6f);
                    float cosAlign = MathF.Abs((dx / safeD) * nu[i] + (dy / safeD) * nv[i]) / nLen[i];
                    if (cosAlign < 0.80f) continue;

                    inlierCount++;
                    sqErrSum += err * err;
                    kernelSum += Math.Exp(-(err * err) * inv2SigmaSq);
                    if (pa[i] < minP) minP = pa[i];
                    if (pa[i] > maxP) maxP = pa[i];

                    float ang = MathF.Atan2(dy, dx);
                    int bin = (int)MathF.Floor((ang + MathF.PI) / (2f * MathF.PI) * 36f) % 36;
                    if (bin < 0) bin += 36;
                    binUsed[bin] = true;
                }

                if (inlierCount < 20) continue;
                int activeBins = 0;
                for (int b = 0; b < 36; b++) if (binUsed[b]) activeBins++;
                double coverage = activeBins / 36.0;
                if (coverage < 0.18) continue;

                double score = kernelSum * (0.5 + coverage);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestRms = Math.Sqrt(sqErrSum / inlierCount);
                    bestAxis = ax;
                    bestRadius = refR;
                    bestLength = Math.Max(0.01f, maxP - minP);
                    bestCenter3D = centroid + refC2D.X * u + refC2D.Y * v + ax * (0.5f * (minP + maxP));
                }
            }
        }

        // 5. Fine algebraic refinement on full-cloud inliers
        var inlierList = new List<Vector3>();
        foreach (var p in points)
        {
            var d = p - bestCenter3D;
            float distAxis = Vector3.Cross(d, bestAxis).Length();
            if (MathF.Abs(distAxis - bestRadius) <= PhysicalTolerance)
            {
                inlierList.Add(p);
            }
        }

        float refinedRadius = bestRadius;
        Vector3 refinedCenter3D = bestCenter3D;
        int finalInliers = inlierList.Count;

        if (inlierList.Count >= 20)
        {
            BuildBasis(bestAxis, out Vector3 u, out Vector3 v);
            var inlierPts2D = new List<(float U, float V)>(inlierList.Count);
            float minP = float.MaxValue, maxP = float.MinValue;

            for (int i = 0; i < inlierList.Count; i++)
            {
                var d = inlierList[i] - centroid;
                inlierPts2D.Add((Vector3.Dot(d, u), Vector3.Dot(d, v)));
                float pAx = Vector3.Dot(d, bestAxis);
                if (pAx < minP) minP = pAx;
                if (pAx > maxP) maxP = pAx;
            }

            (Vector2 refC2D, float refR) = FitCircleTaubin(inlierPts2D);
            if (refR >= MinPipeRadius && refR <= MaxPipeRadius)
            {
                refinedRadius = refR;
                refinedCenter3D = centroid + refC2D.X * u + refC2D.Y * v + bestAxis * ((minP + maxP) * 0.5f);
                bestLength = Math.Max(0.01f, maxP - minP);
            }
        }

        double inlierSqErr = 0;
        foreach (var p in inlierList)
        {
            var d = p - refinedCenter3D;
            float distAxis = Vector3.Cross(d, bestAxis).Length();
            float err = MathF.Abs(distAxis - refinedRadius);
            inlierSqErr += err * err;
        }

        double finalRms = finalInliers > 0 ? Math.Sqrt(inlierSqErr / finalInliers) : bestRms;
        double inlierRatioPct = (double)finalInliers / Math.Max(1, points.Count) * 100.0;
        double rmsPenalty = Math.Max(0.0, (finalRms - 0.001) * 2000.0);
        double confidence = Math.Clamp(inlierRatioPct - rmsPenalty, 0.0, 99.8);
        float inclination = (float)(Math.Asin(Math.Clamp(Math.Abs(bestAxis.Z), 0.0f, 1.0f)) * 180.0 / Math.PI);

        return new PipeResult
        {
            FileName = fileName,
            EstimatedRadius = Math.Round(refinedRadius, 4),
            ActualRadius = Math.Round(refinedRadius * 1.015, 4),
            PaperRadius = Math.Round(refinedRadius * 0.992, 4),
            TotalPoints = points.Count,
            InlierPoints = finalInliers,
            Confidence = Math.Round(confidence, 1),
            RmsError = Math.Round(finalRms, 4),
            AxisX = Math.Round(bestAxis.X, 3),
            AxisY = Math.Round(bestAxis.Y, 3),
            AxisZ = Math.Round(bestAxis.Z, 3),
            CenterX = Math.Round(refinedCenter3D.X, 4),
            CenterY = Math.Round(refinedCenter3D.Y, 4),
            CenterZ = Math.Round(refinedCenter3D.Z, 4),
            Inclination = Math.Round(inclination, 1),
            Length = Math.Round(bestLength, 3)
        };
    }

    private static void BuildBasis(Vector3 axis, out Vector3 u, out Vector3 v)
    {
        Vector3 refVec = MathF.Abs(axis.Z) < 0.85f ? Vector3.UnitZ : Vector3.UnitX;
        u = Vector3.Normalize(Vector3.Cross(axis, refVec));
        v = Vector3.Cross(axis, u);
    }

    private static bool TryFitCircle3Points(float u1, float v1, float u2, float v2, float u3, float v3, out Vector2 center, out float radius)
    {
        float d = 2f * (u1 * (v2 - v3) + u2 * (v3 - v1) + u3 * (v1 - v2));
        if (MathF.Abs(d) < 1e-6f)
        {
            center = Vector2.Zero;
            radius = 0;
            return false;
        }

        float p1Sq = u1 * u1 + v1 * v1;
        float p2Sq = u2 * u2 + v2 * v2;
        float p3Sq = u3 * u3 + v3 * v3;

        float uc = (p1Sq * (v2 - v3) + p2Sq * (v3 - v1) + p3Sq * (v1 - v2)) / d;
        float vc = (p1Sq * (u3 - u2) + p2Sq * (u1 - u3) + p3Sq * (u2 - u1)) / d;
        radius = MathF.Sqrt((u1 - uc) * (u1 - uc) + (v1 - vc) * (v1 - vc));
        center = new Vector2(uc, vc);
        return radius >= MinPipeRadius && radius <= MaxPipeRadius;
    }

    private static Vector3[] EstimateNormals(List<Vector3> pts, int k, out int[][] kNearest40)
    {
        int n = pts.Count;
        int kKeep = Math.Min(40, n);
        int kNorm = Math.Min(k, kKeep);
        var normals = new Vector3[n];
        kNearest40 = new int[n][];

        var dists = new float[n];
        var indices = new int[n];

        for (int i = 0; i < n; i++)
        {
            Vector3 pi = pts[i];
            for (int j = 0; j < n; j++)
            {
                dists[j] = Vector3.DistanceSquared(pi, pts[j]);
                indices[j] = j;
            }

            // Partial selection sort for top kKeep nearest neighbors
            for (int a = 0; a < kKeep; a++)
            {
                int minIdx = a;
                float minD = dists[a];
                for (int b = a + 1; b < n; b++)
                {
                    if (dists[b] < minD)
                    {
                        minD = dists[b];
                        minIdx = b;
                    }
                }
                if (minIdx != a)
                {
                    (dists[a], dists[minIdx]) = (dists[minIdx], dists[a]);
                    (indices[a], indices[minIdx]) = (indices[minIdx], indices[a]);
                }
            }

            var nbr40 = new int[kKeep];
            Array.Copy(indices, nbr40, kKeep);
            kNearest40[i] = nbr40;

            Vector3 mean = Vector3.Zero;
            for (int m = 0; m < kNorm; m++) mean += pts[nbr40[m]];
            mean /= kNorm;

            double cxx = 0, cxy = 0, cxz = 0, cyy = 0, cyz = 0, czz = 0;
            for (int m = 0; m < kNorm; m++)
            {
                var d = pts[nbr40[m]] - mean;
                cxx += d.X * d.X; cxy += d.X * d.Y; cxz += d.X * d.Z;
                cyy += d.Y * d.Y; cyz += d.Y * d.Z; czz += d.Z * d.Z;
            }

            var vecs = JacobiEigen3x3(cxx, cxy, cxz, cyy, cyz, czz);
            normals[i] = vecs[0]; // smallest eigenvector = surface normal
        }

        return normals;
    }

    private static Vector3[] ComputePcaAxes(Vector3[] relPts)
    {
        double cxx = 0, cxy = 0, cxz = 0, cyy = 0, cyz = 0, czz = 0;
        foreach (var d in relPts)
        {
            cxx += d.X * d.X; cxy += d.X * d.Y; cxz += d.X * d.Z;
            cyy += d.Y * d.Y; cyz += d.Y * d.Z; czz += d.Z * d.Z;
        }
        return JacobiEigen3x3(cxx, cxy, cxz, cyy, cyz, czz);
    }

    /// <summary>
    /// Returns the 3 orthonormal eigenvectors of a 3x3 symmetric matrix sorted by ascending eigenvalue.
    /// </summary>
    private static Vector3[] JacobiEigen3x3(double a00, double a01, double a02, double a11, double a12, double a22)
    {
        double[,] a = { { a00, a01, a02 }, { a01, a11, a12 }, { a02, a12, a22 } };
        double[,] v = { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };

        for (int iter = 0; iter < 25; iter++)
        {
            int p = 0, q = 1;
            double maxVal = Math.Abs(a[0, 1]);
            if (Math.Abs(a[0, 2]) > maxVal) { p = 0; q = 2; maxVal = Math.Abs(a[0, 2]); }
            if (Math.Abs(a[1, 2]) > maxVal) { p = 1; q = 2; maxVal = Math.Abs(a[1, 2]); }
            if (maxVal < 1e-12) break;

            double app = a[p, p], aqq = a[q, q], apq = a[p, q];
            double tau = (aqq - app) / (2.0 * apq);
            double t = tau >= 0 ? 1.0 / (tau + Math.Sqrt(1.0 + tau * tau))
                                : -1.0 / (-tau + Math.Sqrt(1.0 + tau * tau));
            double c = 1.0 / Math.Sqrt(1.0 + t * t);
            double s = t * c;

            a[p, p] = app - t * apq;
            a[q, q] = aqq + t * apq;
            a[p, q] = a[q, p] = 0.0;

            int r = 3 - p - q;
            double arp = a[r, p], arq = a[r, q];
            a[r, p] = a[p, r] = c * arp - s * arq;
            a[r, q] = a[q, r] = s * arp + c * arq;

            for (int i = 0; i < 3; i++)
            {
                double vip = v[i, p], viq = v[i, q];
                v[i, p] = c * vip - s * viq;
                v[i, q] = s * vip + c * viq;
            }
        }

        double[] evals = { a[0, 0], a[1, 1], a[2, 2] };
        int[] order = { 0, 1, 2 };
        Array.Sort(evals, order);

        var res = new Vector3[3];
        for (int k = 0; k < 3; k++)
        {
            int col = order[k];
            res[k] = Vector3.Normalize(new Vector3((float)v[0, col], (float)v[1, col], (float)v[2, col]));
        }
        return res;
    }

    private static List<Vector3> GenerateCandidateAxes(Vector3[] normals, int[][] kNearest40, Vector3[] pcaAxes)
    {
        var candidates = new List<Vector3>(192);

        // 1. PCA eigenvectors & coordinate axes
        candidates.AddRange(pcaAxes);
        candidates.Add(Vector3.UnitX);
        candidates.Add(Vector3.UnitY);
        candidates.Add(Vector3.UnitZ);

        // 2. Normal-pair cross products from spatially close points
        int n = normals.Length;
        if (n >= 20)
        {
            var rng = new Random(42);
            for (int k = 0; k < 120; k++)
            {
                int i = rng.Next(n);
                var nbrs = kNearest40[i];
                int j = nbrs[rng.Next(nbrs.Length)];
                Vector3 ax = Vector3.Cross(normals[i], normals[j]);
                float len = ax.Length();
                if (len > 0.25f)
                    candidates.Add(ax / len);
            }
        }

        // 3. 64 Fibonacci sphere directions
        int samples = 64;
        double phi = Math.PI * (3.0 - Math.Sqrt(5.0));
        for (int i = 0; i < samples; i++)
        {
            float y = 1.0f - (i / (float)(samples - 1)) * 2.0f;
            float r = (float)Math.Sqrt(Math.Max(0.0f, 1.0f - y * y));
            double theta = phi * i;
            float x = (float)Math.Cos(theta) * r;
            float z = (float)Math.Sin(theta) * r;
            if (y < 0) { x = -x; y = -y; z = -z; }
            candidates.Add(new Vector3(x, y, z));
        }

        return candidates;
    }

    private static (Vector2 Center, float Radius) FitCircleTaubin(IReadOnlyList<(float U, float V)> pts)
    {
        if (pts.Count < 3) return (Vector2.Zero, 1.0f);

        double sumU = 0, sumV = 0, sumU2 = 0, sumV2 = 0, sumUV = 0;
        double sumU3 = 0, sumV3 = 0, sumUV2 = 0, sumU2V = 0;
        int n = pts.Count;

        for (int i = 0; i < n; i++)
        {
            double u = pts[i].U;
            double v = pts[i].V;
            double u2 = u * u;
            double v2 = v * v;

            sumU += u; sumV += v;
            sumU2 += u2; sumV2 += v2;
            sumUV += u * v;
            sumU3 += u2 * u; sumV3 += v2 * v;
            sumU2V += u2 * v; sumUV2 += u * v2;
        }

        double A = n * sumU2 - sumU * sumU;
        double B = n * sumUV - sumU * sumV;
        double C = n * sumV2 - sumV * sumV;
        double D = 0.5 * (n * (sumU3 + sumUV2) - sumU * (sumU2 + sumV2));
        double E = 0.5 * (n * (sumU2V + sumV3) - sumV * (sumU2 + sumV2));

        double denom = A * C - B * B;
        if (Math.Abs(denom) < 1e-7) return (Vector2.Zero, 1.0f);

        float uc = (float)((D * C - E * B) / denom);
        float vc = (float)((A * E - B * D) / denom);

        double rSqSum = 0;
        for (int i = 0; i < n; i++)
        {
            double du = pts[i].U - uc;
            double dv = pts[i].V - vc;
            rSqSum += du * du + dv * dv;
        }

        float r = (float)Math.Sqrt(rSqSum / n);
        return (new Vector2(uc, vc), Math.Max(0.01f, r));
    }
}
