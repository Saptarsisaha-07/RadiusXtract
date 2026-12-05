using CommunityToolkit.Mvvm.ComponentModel;

namespace RadiusXtract.Models;

public partial class BatchFileItem : ObservableObject
{
    public string FilePath { get; set; } = "";
    public string ConvertedPcdPath { get; set; } = "";
    public string FileName { get; set; } = "";
    public PipeResult? FitResult { get; set; }
    public int[]? RawLabels { get; set; }
    public long InferenceTimeMs { get; set; }
    public string EngineHardware { get; set; } = "";

    [ObservableProperty] private string _pointCount = "-";
    [ObservableProperty] private string _status = "Queued";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _radiusDisplay = "-";
    [ObservableProperty] private string _statusColor = "#9aa2ab";
    [ObservableProperty] private string _statusBg = "#12FFFFFF";
    [ObservableProperty] private string _progressColor = "#3dc7eb";
    [ObservableProperty] private string _dotColor = "#9aa2ab";

    public bool CanInspect => Status == "Done" && FitResult != null;

    partial void OnStatusChanged(string value)
    {
        OnPropertyChanged(nameof(CanInspect));
    }
}
