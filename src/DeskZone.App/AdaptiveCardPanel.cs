using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using Panel = System.Windows.Controls.Panel;
using Size = System.Windows.Size;

namespace DeskZone.App;

/// <summary>
/// Lays out file cards on a uniform grid that always spans the full width.
/// A WrapPanel fed with an exact-fit card width drops the last column when the
/// available width is fractional (after DPI scaling or panel resizing): the
/// per-column remainder accumulates and the Nth card wraps to the next row,
/// leaving a whole empty column on the right. This panel divides the width
/// itself, so a row always keeps the column count derived from its width and
/// the last column cannot disappear.
/// </summary>
public sealed class AdaptiveCardPanel : Panel
{
    private const double MinimumCardWidth = 78;
    private const double HorizontalGap = 6;

    private readonly List<UIElement> _visibleChildren = new();
    private readonly List<double> _rowHeights = new();

    private int _columns = 1;
    private double _columnWidth = MinimumCardWidth + HorizontalGap;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = availableSize.Width;
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0)
        {
            width = MinimumCardWidth + HorizontalGap;
        }

        _columns = Math.Max(
            1,
            (int)Math.Floor((width + HorizontalGap) / (MinimumCardWidth + HorizontalGap)));
        _columnWidth = width / _columns;

        _visibleChildren.Clear();
        _rowHeights.Clear();

        var column = 0;
        var rowHeight = 0.0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }

            child.Measure(new Size(_columnWidth, availableSize.Height));
            if (column == _columns)
            {
                _rowHeights.Add(rowHeight);
                rowHeight = 0;
                column = 0;
            }
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            _visibleChildren.Add(child);
            column++;
        }

        if (column > 0)
        {
            _rowHeights.Add(rowHeight);
        }

        var height = 0.0;
        foreach (var rowHeightValue in _rowHeights)
        {
            height += rowHeightValue;
        }

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var row = 0;
        var column = 0;
        var y = 0.0;
        foreach (var child in _visibleChildren)
        {
            if (column == _columns)
            {
                y += _rowHeights[row];
                row++;
                column = 0;
            }

            child.Arrange(new Rect(column * _columnWidth, y, _columnWidth, _rowHeights[row]));
            column++;
        }

        return finalSize;
    }
}
