using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace User.DayNightCycleHuePlugin
{
    /// <summary>
    /// Shows two sections side by side with the same width, unless the second one needs more. If there is not enough space, the second one is below
    /// the first; a section without a visible neighbor uses the whole width.
    /// </summary>
    public sealed class ColumnsPanel : Panel
    {
        private const double MinColumnWidth = 420;
        private const double DefaultGap = 28;
        private const double RowGap = 10;

        /// <summary>Space between the columns. Within a section, a larger one compensates for the padding of the section.</summary>
        public double ColumnGap { get; set; } = DefaultGap;

        /// <summary>Side by side, the second section never gets narrower than this; the first one has the rest.</summary>
        public double MinSecondWidth { get; set; }

        private double SecondWidth(double width)
        {
            return Math.Max((width - ColumnGap) / 2, MinSecondWidth);
        }

        private List<UIElement> VisibleChildren
        {
            get { return InternalChildren.Cast<UIElement>().Where(c => c != null && c.Visibility != Visibility.Collapsed).ToList(); }
        }

        private bool IsSideBySide(int count, double width)
        {
            return count == 2 && !double.IsInfinity(width) && width + ColumnGap >= 2 * (MinColumnWidth + DefaultGap);
        }

        protected override Size MeasureOverride(Size available)
        {
            var children = VisibleChildren;
            var sideBySide = IsSideBySide(children.Count, available.Width);
            foreach (var child in children)
            {
                var second = SecondWidth(available.Width);
                var width = !sideBySide ? available.Width : child == children[1] ? second : available.Width - ColumnGap - second;
                child.Measure(new Size(width, double.PositiveInfinity));
            }
            if (children.Count == 0) { return new Size(); }
            return sideBySide
                ? new Size(available.Width, children.Max(c => c.DesiredSize.Height))
                : new Size(children.Max(c => c.DesiredSize.Width), children.Sum(c => c.DesiredSize.Height) + RowGap * (children.Count - 1));
        }

        protected override Size ArrangeOverride(Size final)
        {
            var children = VisibleChildren;
            if (IsSideBySide(children.Count, final.Width))
            {
                var second = SecondWidth(final.Width);
                children[0].Arrange(new Rect(0, 0, final.Width - ColumnGap - second, final.Height));
                children[1].Arrange(new Rect(final.Width - second, 0, second, final.Height));
                return final;
            }
            var top = 0.0;
            foreach (var child in children)
            {
                child.Arrange(new Rect(0, top, Math.Max(0, final.Width), child.DesiredSize.Height));
                top += child.DesiredSize.Height + RowGap;
            }
            return final;
        }
    }
}
