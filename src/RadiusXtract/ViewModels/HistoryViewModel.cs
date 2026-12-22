// SPDX-License-Identifier: BSD-3-Clause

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
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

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

    public void RecordMeasurement(PipeResult result, int totalPoints, string method, string unit, string? filePath = null)
    {
        int pct = (int)Math.Round(result.Confidence);
        string color = result.Confidence >= 85 ? "#6fe0a3" : result.Confidence >= 60 ? "#e6c84e" : "#f5905a";
        string bg = result.Confidence >= 85 ? "#244CD18C" : result.Confidence >= 60 ? "#24E6C84E" : "#24F5905A";

        var item = new HistoryItem
        {
            FilePath = filePath ?? "",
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
            bool updatedAny = false;
            foreach (var item in saved)
            {
                if (!item.HasValidFile && TryResolveFilePath(item, persist: false))
                {
                    updatedAny = true;
                }
                Items.Add(item);
            }
            if (updatedAny) Save();
        }
        catch { /* Ignore corrupt history file on startup */ }
    }

    public bool TryResolveFilePath(HistoryItem item, bool persist = true)
    {
        if (item.HasValidFile) return true;
        if (string.IsNullOrWhiteSpace(item.FileName)) return false;

        string candidateName = item.FileName;
        int sepIdx = candidateName.IndexOf(" · Pipe #", StringComparison.Ordinal);
        if (sepIdx > 0)
        {
            candidateName = candidateName[..sepIdx].Trim();
        }
        else
        {
            sepIdx = candidateName.IndexOf(" · ", StringComparison.Ordinal);
            if (sepIdx > 0)
            {
                candidateName = candidateName[..sepIdx].Trim();
            }
        }

        if (string.IsNullOrWhiteSpace(candidateName)) return false;

        var searchDirs = new System.Collections.Generic.List<string>();
        string? dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int depth = 0; depth < 6 && !string.IsNullOrEmpty(dir); depth++)
        {
            searchDirs.Add(Path.Combine(dir, "VerificationData", "Benchmarks"));
            searchDirs.Add(Path.Combine(dir, "VerificationData", "Samples"));
            searchDirs.Add(Path.Combine(dir, "VerificationData"));
            searchDirs.Add(dir);
            dir = Directory.GetParent(dir)?.FullName;
        }

        string cwd = Directory.GetCurrentDirectory();
        searchDirs.Add(Path.Combine(cwd, "VerificationData", "Benchmarks"));
        searchDirs.Add(Path.Combine(cwd, "VerificationData", "Samples"));
        searchDirs.Add(Path.Combine(cwd, "VerificationData"));
        searchDirs.Add(cwd);
        searchDirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        searchDirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        searchDirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));

        foreach (string folder in searchDirs)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) continue;
                string full = Path.Combine(folder, candidateName);
                if (File.Exists(full))
                {
                    item.FilePath = full;
                    if (persist) Save();
                    return true;
                }
            }
            catch { /* Ignore inaccessible folders */ }
        }

        return false;
    }

    public void SaveChanges() => Save();

    private void Save()
    {
        try
        {
            string? dir = Path.GetDirectoryName(HistoryFilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(Items, IndentedJson);
            File.WriteAllText(HistoryFilePath, json);
        }
        catch { /* Ignore persistence write errors */ }
    }
}
