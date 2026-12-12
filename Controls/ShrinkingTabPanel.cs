using System.Windows;
using System.Windows.Controls;

namespace KioskBrowser.Controls;

/// <summary>
/// Lays tabs out in a row like Chrome: each tab is MaxTabWidth wide, and they
/// shrink evenly (down to MinTabWidth) when there is not enough room.
/// </summary>
public sealed class ShrinkingTabPanel : Panel
{
    public static readonly DependencyProperty MaxTabWidthProperty = DependencyProperty.Register(
        nameof(MaxTabWidth), typeof(double), typeof(ShrinkingTabPanel),
        new FrameworkPropertyMetadata(240.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MinTabWidthProperty = DependencyProperty.Register(
        nameof(MinTabWidth), typeof(double), typeof(ShrinkingTabPanel),
        new FrameworkPropertyMetadata(44.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double MaxTabWidth
    {
        get => (double)GetValue(MaxTabWidthProperty);
        set => SetValue(MaxTabWidthProperty, value);
    }

    public double MinTabWidth
    {
        get => (double)GetValue(MinTabWidthProperty);
        set => SetValue(MinTabWidthProperty, value);
    }

    private double TabWidth(double available, int count)
    {
        if (count == 0) return 0;
        if (double.IsInfinity(available)) return MaxTabWidth;
        return Math.Max(MinTabWidth, Math.Min(MaxTabWidth, available / count));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = InternalChildren.Count;
        var width = TabWidth(availableSize.Width, count);
        double height = 0;

        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(width, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        return new Size(width * count, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var count = InternalChildren.Count;
        var width = TabWidth(finalSize.Width, count);
        double x = 0;

        foreach (UIElement child in InternalChildren)
        {
            child.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width;
        }

        return finalSize;
    }
}
