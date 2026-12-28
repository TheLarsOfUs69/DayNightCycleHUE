using System;
using System.Windows;
using System.Windows.Controls;

namespace User.DayNightCycleHuePlugin
{
    /// <summary>
    /// A list (first child) with the details of the selected entry (second child). Side by side, the list is as high as the details.
    /// If there is not enough space, the list is above the details, uses the whole width and shows a limited number of entries.
    /// </summary>
    public sealed class ListDetailsPanel : Panel
    {
        private const double ListWidth = 252;
        private const double ColumnGap = 20;
        private const double MinDetailsWidth = 340;
        private const double RowGap = 14;
        /// <summary>The entries have this margin on the right, for the scroll bar; without it, they end exactly above the details.</summary>
        private const double ItemMargin = 8;
        /// <summary>Five entries of 40 with a distance of 6 (style SimulationItem).</summary>
        private const double MaxListHeight = 5 * 46;

        public static bool IsStacked(double width)
        {
            return width < ListWidth + ColumnGap + MinDetailsWidth;
        }

        protected override Size MeasureOverride(Size available)
        {
            UIElement list = InternalChildren[0], details = InternalChildren[1];
            if (IsStacked(available.Width))
            {
                list.Measure(new Size(available.Width + ItemMargin, MaxListHeight));
                details.Measure(new Size(available.Width, double.PositiveInfinity));
                return new Size(Math.Min(available.Width, details.DesiredSize.Width), DetailsTop + details.DesiredSize.Height);
            }
            details.Measure(new Size(available.Width - ListWidth - ColumnGap, double.PositiveInfinity));
            list.Measure(new Size(ListWidth, details.DesiredSize.Height));
            return new Size(ListWidth + ColumnGap + details.DesiredSize.Width, details.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size final)
        {
            UIElement list = InternalChildren[0], details = InternalChildren[1];
            if (IsStacked(final.Width))
            {
                list.Arrange(new Rect(0, 0, final.Width + ItemMargin, list.DesiredSize.Height));
                details.Arrange(new Rect(0, DetailsTop, final.Width, details.DesiredSize.Height));
                return final;
            }
            list.Arrange(new Rect(0, 0, ListWidth, details.DesiredSize.Height));
            details.Arrange(new Rect(ListWidth + ColumnGap, 0, final.Width - ListWidth - ColumnGap, details.DesiredSize.Height));
            return final;
        }

        private double DetailsTop
        {
            get { return InternalChildren[0].DesiredSize.Height > 0 ? InternalChildren[0].DesiredSize.Height + RowGap : 0; }
        }
    }
}
