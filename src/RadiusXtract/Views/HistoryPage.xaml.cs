// SPDX-License-Identifier: BSD-3-Clause

using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RadiusXtract.Helpers;
using RadiusXtract.Models;
using RadiusXtract.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace RadiusXtract.Views;

public sealed partial class HistoryPage : UserControl
{
    public HistoryViewModel ViewModel { get; } = new();

    public event EventHandler<string>? OpenFileRequested;

    public HistoryPage()
    {
        this.InitializeComponent();
    }

    private async void OnHistoryRowTapped(object sender, TappedRoutedEventArgs e)
    {
        if (IsFromButton(e.OriginalSource, sender as DependencyObject)) return;
        if (sender is FrameworkElement fe && fe.DataContext is HistoryItem item)
        {
            await TryOpenHistoryItemAsync(item);
        }
    }

    private void OnCopyItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is HistoryItem item)
        {
            CopyItemSummary(item);
            ToolTipService.SetToolTip(btn, "Copied!");
        }
    }

    private async void OnOpenItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is HistoryItem item)
        {
            await TryOpenHistoryItemAsync(item);
        }
    }

    private async Task TryOpenHistoryItemAsync(HistoryItem item)
    {
        if (ViewModel.TryResolveFilePath(item))
        {
            OpenFileRequested?.Invoke(this, item.FilePath);
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = this.XamlRoot,
            RequestedTheme = ElementTheme.Dark,
            Title = "Source scan not found",
            Content = $"Could not locate \"{item.FileName}\" automatically. Would you like to locate the file on disk?",
            PrimaryButtonText = "Locate file",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var file = await PointCloudPickerHelper.PickSingleScanAsync();
        if (file == null) return;

        item.FilePath = file.Path;
        ViewModel.SaveChanges();
        OpenFileRequested?.Invoke(this, item.FilePath);
    }

    private static bool IsFromButton(object? source, DependencyObject? stopAt)
    {
        var current = source as DependencyObject;
        while (current != null && !ReferenceEquals(current, stopAt))
        {
            if (current is Button) return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private static void CopyItemSummary(HistoryItem item)
    {
        var dp = new DataPackage();
        dp.SetText(item.FormatSummaryText());
        Clipboard.SetContent(dp);
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        ViewModel.Clear();
    }

    private async void OnExportCsvClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Items.Count == 0) return;

        var picker = new FileSavePicker();
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        picker.FileTypeChoices.Add("CSV File", new List<string> { ".csv" });
        picker.SuggestedFileName = $"RadiusXtract_History_{DateTime.Now:yyyyMMdd_HHmmss}.csv";

        var window = (Application.Current as App)?.MainWindow;
        if (window != null)
        {
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
        }

        var file = await picker.PickSaveFileAsync();
        if (file == null) return;

        var sb = new StringBuilder();
        sb.AppendLine("FileName,Date,Points,Method,Radius,Diameter,Fit");
        foreach (var item in ViewModel.Items)
        {
            sb.AppendLine($"\"{item.FileName.Replace("\"", "\"\"")}\",\"{item.Date}\",\"{item.PointCount}\",\"{item.Method}\",\"{item.RadiusDisplay}\",\"{item.DiameterDisplay}\",\"{item.FitLabel}\"");
        }

        await FileIO.WriteTextAsync(file, sb.ToString());
    }
}
