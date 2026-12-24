// SPDX-License-Identifier: BSD-4-Clause

using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Foundation;

namespace RadiusXtract.Helpers;

/// <summary>
/// Shared chunked WebView2 bridge for streaming point clouds and label updates to pointcloud_viewer.html.
/// </summary>
public static class PointCloudViewportBridge
{
    private const int ChunkPoints = 32_768;

    public static async Task<bool> InitializeViewerAsync(
        WebView2 viewport,
        TypedEventHandler<CoreWebView2, CoreWebView2WebMessageReceivedEventArgs> messageHandler)
    {
        if (viewport.CoreWebView2 != null) return true;

        await viewport.EnsureCoreWebView2Async();
        if (viewport.CoreWebView2 == null) return false;

        viewport.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;
        viewport.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        viewport.CoreWebView2.WebMessageReceived += messageHandler;

        string htmlPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "pointcloud_viewer.html");
        if (File.Exists(htmlPath))
        {
            viewport.CoreWebView2.Navigate(htmlPath);
        }

        return true;
    }

    public static void SendJson(CoreWebView2? webView, object payload)
    {
        if (webView == null) return;
        string json = JsonSerializer.Serialize(payload);
        webView.PostWebMessageAsJson(json);
    }

    public static void UploadPointCloud(
        CoreWebView2? webView,
        IReadOnlyList<Vector3> points,
        float[]? outlierArray,
        float[]? labelArray)
    {
        if (webView == null || points.Count == 0) return;

        int n = points.Count;
        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;

        for (int i = 0; i < n; i++)
        {
            var p = points[i];
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Z < minZ) minZ = p.Z;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
            if (p.Z > maxZ) maxZ = p.Z;
        }

        float cx = (minX + maxX) / 2f;
        float cy = (minY + maxY) / 2f;
        float cz = (minZ + maxZ) / 2f;
        float modelRad = Math.Max(maxX - minX, Math.Max(maxY - minY, maxZ - minZ)) / 2f;
        if (modelRad < 0.001f) modelRad = 1.0f;

        bool hasOutliers = outlierArray != null && outlierArray.Length == n;
        bool hasLabels = labelArray != null && labelArray.Length == n;

        SendJson(webView, new
        {
            type = "loadPointsBegin",
            totalPoints = n,
            hasOutliers,
            hasLabels,
            center = new[] { cx, cy, cz },
            boundsMin = new[] { minX, minY, minZ },
            boundsMax = new[] { maxX, maxY, maxZ },
            modelRadius = modelRad
        });

        int firstBatch = Math.Min(ChunkPoints, n);
        float[] posChunkFloats = new float[firstBatch * 3];
        byte[] posChunkBytes = new byte[firstBatch * 3 * sizeof(float)];
        byte[]? outChunkBytes = hasOutliers ? new byte[firstBatch * sizeof(float)] : null;
        byte[]? lblChunkBytes = hasLabels ? new byte[firstBatch * sizeof(float)] : null;

        for (int offset = 0; offset < n; offset += ChunkPoints)
        {
            int count = Math.Min(ChunkPoints, n - offset);
            int byteLen3 = count * 3 * sizeof(float);
            int byteLen1 = count * sizeof(float);

            for (int j = 0; j < count; j++)
            {
                var p = points[offset + j];
                int fIdx = j * 3;
                posChunkFloats[fIdx] = p.X;
                posChunkFloats[fIdx + 1] = p.Y;
                posChunkFloats[fIdx + 2] = p.Z;
            }

            Buffer.BlockCopy(posChunkFloats, 0, posChunkBytes, 0, byteLen3);
            string posBase64 = Convert.ToBase64String(posChunkBytes, 0, byteLen3);

            string? outBase64 = null;
            if (outChunkBytes != null && outlierArray != null)
            {
                Buffer.BlockCopy(outlierArray, offset * sizeof(float), outChunkBytes, 0, byteLen1);
                outBase64 = Convert.ToBase64String(outChunkBytes, 0, byteLen1);
            }

            string? lblBase64 = null;
            if (lblChunkBytes != null && labelArray != null)
            {
                Buffer.BlockCopy(labelArray, offset * sizeof(float), lblChunkBytes, 0, byteLen1);
                lblBase64 = Convert.ToBase64String(lblChunkBytes, 0, byteLen1);
            }

            SendJson(webView, new
            {
                type = "loadPointsChunk",
                offset,
                count,
                pointsBase64 = posBase64,
                outliersBase64 = outBase64,
                labelsBase64 = lblBase64
            });
        }

        SendJson(webView, new
        {
            type = "loadPointsEnd",
            totalPoints = n
        });
    }

    public static void UpdateLabels(CoreWebView2? webView, int[] labels)
    {
        if (webView == null || labels.Length == 0) return;

        int n = labels.Length;
        float[] floats = new float[Math.Min(ChunkPoints, n)];

        SendJson(webView, new { type = "updateLabelsBegin" });

        byte[] chunkBytes = new byte[Math.Min(ChunkPoints, n) * sizeof(float)];
        for (int offset = 0; offset < n; offset += ChunkPoints)
        {
            int count = Math.Min(ChunkPoints, n - offset);
            int byteLen = count * sizeof(float);
            for (int i = 0; i < count; i++) floats[i] = labels[offset + i];
            Buffer.BlockCopy(floats, 0, chunkBytes, 0, byteLen);
            SendJson(webView, new
            {
                type = "updateLabelsChunk",
                offset,
                labelsBase64 = Convert.ToBase64String(chunkBytes, 0, byteLen)
            });
        }
    }
}
