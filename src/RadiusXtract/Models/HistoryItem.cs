// SPDX-License-Identifier: BSD-4-Clause

using System.IO;
using System.Text.Json.Serialization;

namespace RadiusXtract.Models;

public class HistoryItem
{
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Date { get; set; } = "";
    public string PointCount { get; set; } = "";
    public string Method { get; set; } = "RANSAC";
    public string RadiusDisplay { get; set; } = "";
    public string DiameterDisplay { get; set; } = "";
    public int FitPercent { get; set; }
    public string FitLabel { get; set; } = "";
    public string FitColor { get; set; } = "#6fe0a3";
    public string FitBg { get; set; } = "#2418CC8C";

    [JsonIgnore]
    public bool HasValidFile => !string.IsNullOrWhiteSpace(FilePath) && File.Exists(FilePath);

    public string FormatSummaryText() =>
        $"{FileName} | {Date} | Points: {PointCount} | Method: {Method} | Radius: {RadiusDisplay} | Diameter: {DiameterDisplay} | Fit: {FitLabel}";
}
