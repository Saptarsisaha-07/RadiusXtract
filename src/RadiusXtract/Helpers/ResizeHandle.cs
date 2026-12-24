// SPDX-License-Identifier: BSD-4-Clause

using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace RadiusXtract.Helpers;

public enum ResizeDirection
{
    None,
    Left,
    Right,
    Top,
    Bottom,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight
}

/// <summary>
/// Transparent pointer hit-target overlay that exposes a WinUI 3 system resize cursor
/// matching its configured edge or corner direction.
/// </summary>
public sealed class ResizeHandle : Grid
{
    private ResizeDirection _direction;

    public ResizeHandle()
    {
        // Transparent background ensures XAML pointer hit-testing activates across the strip.
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    public ResizeDirection Direction
    {
        get => _direction;
        set
        {
            _direction = value;
            ProtectedCursor = InputSystemCursor.Create(GetCursorShape(value));
        }
    }

    private static InputSystemCursorShape GetCursorShape(ResizeDirection direction) => direction switch
    {
        ResizeDirection.Left or ResizeDirection.Right => InputSystemCursorShape.SizeWestEast,
        ResizeDirection.Top or ResizeDirection.Bottom => InputSystemCursorShape.SizeNorthSouth,
        ResizeDirection.TopLeft or ResizeDirection.BottomRight => InputSystemCursorShape.SizeNorthwestSoutheast,
        ResizeDirection.TopRight or ResizeDirection.BottomLeft => InputSystemCursorShape.SizeNortheastSouthwest,
        _ => InputSystemCursorShape.Arrow
    };
}
