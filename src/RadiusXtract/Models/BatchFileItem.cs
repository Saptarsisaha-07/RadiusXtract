// SPDX-License-Identifier: BSD-4-Clause

using CommunityToolkit.Mvvm.ComponentModel;

namespace RadiusXtract.Models;

public partial class BatchFileItem : ObservableObject
{
    public string ConvertedPcdPath { get; set; } = "";
    public List<PipeResult> PipeResults { get; set; } = new();

    [ObservableProperty] private string _filePath = "";
    [ObservableProperty] private string _fileName = "";
    [ObservableProperty] private string _pointCount = "-";
    [ObservableProperty] private string _pipeCountDisplay = "-";
    [ObservableProperty] private string _status = "Queued";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _radiusDisplay = "-";
    [ObservableProperty] private string _statusColor = "#9aa2ab";
    [ObservableProperty] private string _statusBg = "#12FFFFFF";
    [ObservableProperty] private string _dotColor = "#9aa2ab";
    [ObservableProperty] private bool _canModify = true;

    public bool CanInspect => Status == "Done" && PipeResults.Count > 0;

    partial void OnStatusChanged(string value)
    {
        OnPropertyChanged(nameof(CanInspect));
    }

    public void ReplaceWithFile(string newFilePath)
    {
        FilePath = newFilePath;
        FileName = System.IO.Path.GetFileName(newFilePath);
        ConvertedPcdPath = "";
        ResetToQueued();
    }

    public void ResetToQueued()
    {
        PipeResults = new();
        PointCount = "-";
        PipeCountDisplay = "-";
        Status = "Queued";
        Progress = 0;
        RadiusDisplay = "-";
        StatusColor = "#9aa2ab";
        StatusBg = "#12FFFFFF";
        DotColor = "#9aa2ab";
    }
}
