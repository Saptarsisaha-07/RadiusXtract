// SPDX-License-Identifier: BSD-3-Clause

using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using RadiusXtract.Models;

namespace RadiusXtract.ViewModels;

public partial class BatchViewModel : ObservableObject
{
    public ObservableCollection<BatchFileItem> Files { get; } = new();

    [ObservableProperty] private bool _isProcessing;
    [ObservableProperty] private bool _isCancelling;

    public int TotalFiles => Files.Count;
    public int CompletedFiles => Files.Count(f => f.Status == "Done");
    public int InProgressFiles => Files.Count(f => f.Status == "Processing");
    public int FailedFiles => Files.Count(f => f.Status == "Error");
    public bool IsEmpty => Files.Count == 0;
    public bool CanStart => !IsProcessing && Files.Any(f => f.Status is "Queued" or "Error");
    public bool CanCancel => IsProcessing && !IsCancelling;
    public bool CanClear => !IsProcessing && Files.Count > 0;
    public bool CanAddFiles => !IsProcessing;

    public BatchViewModel()
    {
        Files.CollectionChanged += (_, _) => NotifyStatsChanged();
    }

    public void NotifyStatsChanged()
    {
        OnPropertyChanged(nameof(TotalFiles));
        OnPropertyChanged(nameof(CompletedFiles));
        OnPropertyChanged(nameof(InProgressFiles));
        OnPropertyChanged(nameof(FailedFiles));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanClear));
    }

    partial void OnIsProcessingChanged(bool value)
    {
        foreach (var item in Files)
        {
            item.CanModify = !value;
        }
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanClear));
        OnPropertyChanged(nameof(CanAddFiles));
    }

    partial void OnIsCancellingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanCancel));
    }
}
