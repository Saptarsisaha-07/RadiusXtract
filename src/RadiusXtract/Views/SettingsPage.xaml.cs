// SPDX-License-Identifier: BSD-4-Clause

using System.Diagnostics;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RadiusXtract.ViewModels;

namespace RadiusXtract.Views;

public sealed partial class SettingsPage : UserControl
{
    public SettingsViewModel ViewModel { get; } = new();
    private bool _isInitializing = true;

    public SettingsPage()
    {
        this.InitializeComponent();
        SyncUnitRadioButtons();
        _isInitializing = false;

        ViewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(ViewModel.DefaultUnit))
            {
                SyncUnitRadioButtons();
            }
        };
    }

    private void SyncUnitRadioButtons()
    {
        if (ViewModel.DefaultUnit == "m") RbM.IsChecked = true;
        else if (ViewModel.DefaultUnit == "in") RbIn.IsChecked = true;
        else RbMm.IsChecked = true;
    }

    private void OnUnitChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        if (sender is RadioButton rb && rb.Tag != null)
        {
            ViewModel.DefaultUnit = rb.Tag.ToString() ?? "mm";
        }
    }

    private void OnOpenDataFolderClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(SettingsViewModel.DataDirectoryPath);
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{SettingsViewModel.DataDirectoryPath}\"",
            UseShellExecute = true
        });
    }

    private void OnResetDefaultsClick(object sender, RoutedEventArgs e)
    {
        ViewModel.ResetToDefaults();
    }
}
