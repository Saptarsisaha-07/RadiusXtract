// SPDX-License-Identifier: BSD-3-Clause

using System;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;

namespace RadiusXtract.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    public static readonly string DataDirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RadiusXtract");

    private static readonly string SettingsFilePath = Path.Combine(DataDirectoryPath, "settings.json");
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    private bool _isLoading;

    // Units
    [ObservableProperty] private string _defaultUnit = "mm";

    // Viewport defaults
    [ObservableProperty] private bool _autoRotateOnLoad = true;
    [ObservableProperty] private bool _showAxisGizmo = true;
    [ObservableProperty] private bool _loadFullDensity;

    // 3D Controls
    [ObservableProperty] private bool _swapMouseButtons;
    [ObservableProperty] private string _middleDragAction = "pan";
    [ObservableProperty] private bool _invertZoom;

    public int MouseLayoutIndex
    {
        get => SwapMouseButtons ? 1 : 0;
        set
        {
            bool next = value == 1;
            if (SwapMouseButtons != next)
            {
                SwapMouseButtons = next;
                OnPropertyChanged(nameof(MouseLayoutIndex));
            }
        }
    }

    public int MiddleDragIndex
    {
        get => MiddleDragAction switch
        {
            "orbit" => 1,
            "none" => 2,
            _ => 0
        };
        set
        {
            string next = value switch
            {
                1 => "orbit",
                2 => "none",
                _ => "pan"
            };
            if (MiddleDragAction != next)
            {
                MiddleDragAction = next;
                OnPropertyChanged(nameof(MiddleDragIndex));
            }
        }
    }

    public SettingsViewModel()
    {
        Load();
    }

    partial void OnDefaultUnitChanged(string value) => Save();
    partial void OnAutoRotateOnLoadChanged(bool value) => Save();
    partial void OnShowAxisGizmoChanged(bool value) => Save();
    partial void OnLoadFullDensityChanged(bool value) => Save();

    partial void OnSwapMouseButtonsChanged(bool value)
    {
        OnPropertyChanged(nameof(MouseLayoutIndex));
        Save();
    }

    partial void OnMiddleDragActionChanged(string value)
    {
        OnPropertyChanged(nameof(MiddleDragIndex));
        Save();
    }

    partial void OnInvertZoomChanged(bool value) => Save();

    public void ResetToDefaults()
    {
        _isLoading = true;
        try
        {
            DefaultUnit = "mm";
            AutoRotateOnLoad = true;
            ShowAxisGizmo = true;
            LoadFullDensity = false;
            SwapMouseButtons = false;
            MiddleDragAction = "pan";
            InvertZoom = false;
        }
        finally
        {
            _isLoading = false;
        }
        Save();
    }

    private sealed class SettingsData
    {
        public string DefaultUnit { get; set; } = "mm";
        public bool AutoRotateOnLoad { get; set; } = true;
        public bool ShowAxisGizmo { get; set; } = true;
        public bool LoadFullDensity { get; set; }
        public bool SwapMouseButtons { get; set; }
        public string MiddleDragAction { get; set; } = "pan";
        public bool InvertZoom { get; set; }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(SettingsFilePath)) return;
            string json = File.ReadAllText(SettingsFilePath);
            var data = JsonSerializer.Deserialize<SettingsData>(json);
            if (data == null) return;

            _isLoading = true;
            DefaultUnit = data.DefaultUnit is "mm" or "m" or "in" ? data.DefaultUnit : "mm";
            AutoRotateOnLoad = data.AutoRotateOnLoad;
            ShowAxisGizmo = data.ShowAxisGizmo;
            LoadFullDensity = data.LoadFullDensity;
            SwapMouseButtons = data.SwapMouseButtons;
            MiddleDragAction = data.MiddleDragAction is "pan" or "orbit" or "none" ? data.MiddleDragAction : "pan";
            InvertZoom = data.InvertZoom;
        }
        catch { /* Ignore corrupt settings file */ }
        finally
        {
            _isLoading = false;
        }
    }

    private void Save()
    {
        if (_isLoading) return;
        try
        {
            Directory.CreateDirectory(DataDirectoryPath);
            var data = new SettingsData
            {
                DefaultUnit = DefaultUnit,
                AutoRotateOnLoad = AutoRotateOnLoad,
                ShowAxisGizmo = ShowAxisGizmo,
                LoadFullDensity = LoadFullDensity,
                SwapMouseButtons = SwapMouseButtons,
                MiddleDragAction = MiddleDragAction,
                InvertZoom = InvertZoom
            };
            File.WriteAllText(SettingsFilePath, JsonSerializer.Serialize(data, IndentedJson));
        }
        catch { /* Ignore persistence errors */ }
    }
}
