using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RadiusXtract.ViewModels;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace RadiusXtract.Views;

public sealed partial class HistoryPage : UserControl
{
    public HistoryViewModel ViewModel { get; } = new();

    public HistoryPage()
    {
        this.InitializeComponent();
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
