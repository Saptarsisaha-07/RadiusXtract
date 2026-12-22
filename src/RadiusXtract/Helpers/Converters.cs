// SPDX-License-Identifier: BSD-3-Clause

using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Collections.Concurrent;

namespace RadiusXtract.Helpers;

/// <summary>
/// Shared UI utility methods for hex-brush parsing/caching and side-panel slide transitions.
/// </summary>
public static class UiThemeHelpers
{
    private static readonly ConcurrentDictionary<string, SolidColorBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);

    public static SolidColorBrush GetBrush(string? hexColor)
    {
        if (string.IsNullOrWhiteSpace(hexColor))
        {
            return new SolidColorBrush(Colors.Transparent);
        }

        return BrushCache.GetOrAdd(hexColor, static key =>
        {
            string hex = key.Replace("#", "");
            byte a = 255, r = 0, g = 0, b = 0;

            if (hex.Length == 8)
            {
                a = System.Convert.ToByte(hex.Substring(0, 2), 16);
                r = System.Convert.ToByte(hex.Substring(2, 2), 16);
                g = System.Convert.ToByte(hex.Substring(4, 2), 16);
                b = System.Convert.ToByte(hex.Substring(6, 2), 16);
            }
            else if (hex.Length == 6)
            {
                r = System.Convert.ToByte(hex.Substring(0, 2), 16);
                g = System.Convert.ToByte(hex.Substring(2, 2), 16);
                b = System.Convert.ToByte(hex.Substring(4, 2), 16);
            }
            else
            {
                return new SolidColorBrush(Colors.Transparent);
            }

            return new SolidColorBrush(Windows.UI.Color.FromArgb(a, r, g, b));
        });
    }

    public static void SlidePanel(TranslateTransform transform, double targetX, bool animate)
    {
        if (!animate)
        {
            transform.X = targetX;
            return;
        }

        var storyboard = new Storyboard();
        var animation = new DoubleAnimation
        {
            To = targetX,
            Duration = new Duration(TimeSpan.FromMilliseconds(250)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(animation, transform);
        Storyboard.SetTargetProperty(animation, "X");
        storyboard.Children.Add(animation);
        storyboard.Begin();
    }
}

public class BoolToVisConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public class InverseBoolToVisConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public class ProgressTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => $"{value}%";

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}

public class StringToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        UiThemeHelpers.GetBrush(value as string);

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotImplementedException();
}
