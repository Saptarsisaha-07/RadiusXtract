// SPDX-License-Identifier: BSD-4-Clause

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using RadiusXtract.Services;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace RadiusXtract.Helpers;

/// <summary>
/// Shared Windows file-picker helper configured for supported point cloud &amp; LiDAR formats.
/// </summary>
public static class PointCloudPickerHelper
{
    public static FileOpenPicker CreatePointCloudPicker(
        PickerLocationId startLocation = PickerLocationId.Downloads,
        PickerViewMode viewMode = PickerViewMode.List)
    {
        var picker = new FileOpenPicker
        {
            ViewMode = viewMode,
            SuggestedStartLocation = startLocation
        };

        foreach (string ext in LidarConversionService.SupportedExtensions)
        {
            picker.FileTypeFilter.Add(ext);
        }

        Window? window = (Application.Current as App)?.MainWindow;
        if (window != null)
        {
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
        }

        return picker;
    }

    public static async Task<StorageFile?> PickSingleScanAsync(
        PickerLocationId startLocation = PickerLocationId.Downloads)
    {
        var picker = CreatePointCloudPicker(startLocation);
        return await picker.PickSingleFileAsync();
    }

    public static async Task<IReadOnlyList<StorageFile>> PickMultipleScansAsync(
        PickerLocationId startLocation = PickerLocationId.Downloads)
    {
        var picker = CreatePointCloudPicker(startLocation);
        var files = await picker.PickMultipleFilesAsync();
        return files ?? Array.Empty<StorageFile>();
    }
}
