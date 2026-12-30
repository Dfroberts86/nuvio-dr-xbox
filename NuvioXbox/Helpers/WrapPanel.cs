using System;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace NuvioXbox.Helpers
{
    /// <summary>
    /// Minimal wrapping panel for variable-width chips. ItemsWrapGrid assumes a
    /// uniform cell size, which causes differently sized chips to overlap.
    /// </summary>
    public sealed class WrapPanel : Panel
    {
        public double HorizontalSpacing { get; set; }
        public double VerticalSpacing { get; set; }

        protected override Size MeasureOverride(Size availableSize)
        {
            double maxWidth = double.IsInfinity(availableSize.Width) || double.IsNaN(availableSize.Width)
                ? double.PositiveInfinity
                : availableSize.Width;

            double lineWidth = 0;
            double lineHeight = 0;
            double totalWidth = 0;
            double totalHeight = 0;
            bool any = false;

            foreach (UIElement child in Children)
            {
                if (child == null) continue;
                child.Measure(new Size(maxWidth, double.PositiveInfinity));
                var desired = child.DesiredSize;
                if (desired.Width <= 0 && desired.Height <= 0) continue;

                double nextWidth = lineWidth <= 0
                    ? desired.Width
                    : lineWidth + HorizontalSpacing + desired.Width;
                if (lineWidth > 0 && nextWidth > maxWidth)
                {
                    totalWidth = Math.Max(totalWidth, lineWidth);
                    totalHeight += lineHeight + VerticalSpacing;
                    lineWidth = desired.Width;
                    lineHeight = desired.Height;
                }
                else
                {
                    lineWidth = nextWidth;
                    lineHeight = Math.Max(lineHeight, desired.Height);
                }
                any = true;
            }

            if (any)
            {
                totalWidth = Math.Max(totalWidth, lineWidth);
                totalHeight += lineHeight;
            }
            return new Size(totalWidth, totalHeight);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double maxWidth = double.IsInfinity(finalSize.Width) || double.IsNaN(finalSize.Width)
                ? double.PositiveInfinity
                : finalSize.Width;
            double x = 0;
            double y = 0;
            double lineHeight = 0;
            bool hasLineItem = false;

            foreach (UIElement child in Children)
            {
                if (child == null) continue;
                var desired = child.DesiredSize;
                if (desired.Width <= 0 && desired.Height <= 0) continue;

                if (hasLineItem && x + desired.Width > maxWidth)
                {
                    x = 0;
                    y += lineHeight + VerticalSpacing;
                    lineHeight = 0;
                    hasLineItem = false;
                }
                child.Arrange(new Rect(x, y, desired.Width, desired.Height));
                x += desired.Width + HorizontalSpacing;
                lineHeight = Math.Max(lineHeight, desired.Height);
                hasLineItem = true;
            }
            return finalSize;
        }
    }
}
