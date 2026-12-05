using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using RadiusXtract.Helpers;
using RadiusXtract.Models;

namespace RadiusXtract.ViewModels;

public partial class HistoryViewModel : ObservableObject
{
    private static readonly string HistoryFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RadiusXtract",
        "history.json");

    public ObservableCollection<HistoryItem> Items { get; } = new();

    public int RunCount => Items.Count;
    public bool HasItems => Items.Count > 0;
    public bool IsEmpty => Items.Count == 0;

    public HistoryViewModel()
    {
        Items.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(RunCount));
            OnPropertyChanged(nameof(HasItems));
            OnPropertyChanged(nameof(IsEmpty));
        };
        Load();
    }

    public void RecordMeasurement(PipeResult result, int totalPoints, string method, string unit)
    {
        int pct = (int)Math.Round(result.Confidence);
        string color = pct >= 90 ? "#6fe0a3" : pct >= 75 ? "#e6c84e" : "#f5905a";
        string bg = pct >= 90 ? "#244CD18C" : pct >= 75 ? "#24E6C84E" : "#24F5905A";

        var item = new HistoryItem
        {
            FileName = result.FileName,
            Date = DateTime.Now.ToString("MMM dd, yyyy · HH:mm"),
            PointCount = totalPoints.ToString("N0"),
            Method = method,
            RadiusDisplay = $"{UnitConverter.Format(result.EstimatedRadius, unit)} {unit}",
            DiameterDisplay = $"{UnitConverter.Format(result.EstimatedRadius * 2, unit)} {unit}",
            FitPercent = pct,
            FitLabel = $"{result.Confidence:F1}%",
            FitColor = color,
            FitBg = bg
        };

        Items.Insert(0, item);
        Save();
    }

    public void Clear()
    {
        Items.Clear();
        Save();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(HistoryFilePath)) return;
            string json = File.ReadAllText(HistoryFilePath);
            var saved = JsonSerializer.Deserialize<HistoryItem[]>(json);
            if (saved == null) return;
            foreach (var item in saved)
            {
                Items.Add(item);
            }
        }
        catch { /* Ignore corrupt history file on startup */ }
    }

    private void Save()
    {
        try
        {
            string? dir = Path.GetDirectoryName(HistoryFilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(Items, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(HistoryFilePath, json);
        }
        catch { /* Ignore persistence write errors */ }
    }
}
