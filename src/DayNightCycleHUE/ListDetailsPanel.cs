using System;
using System.Windows;
using System.Windows.Controls;

namespace User.DayNightCycleHuePlugin
{
    /// <summary>
    /// A list (first child) with the details of the selected entry (second child) and buttons below the list (third child). Side by side, list and
    /// buttons are together as high as the details.
    /// If there is not enough space, the list is above the details, uses the whole width and shows a limited number of entries.
    /// </summary>
    public sealed class ListDetailsPanel : Panel
    {
        private const double ListWidth = 252;
        private const double ColumnGap = 20;
        private const double MinDetailsWidth = 340;
        private const double RowGap = 14;
        private const double ButtonGap = 12;
        /// <summary>Margin below the fields at the end of the details.</summary>
        private const double DetailsMargin = 6;
        /// <summary>The entries have this margin on the right, for the scroll bar; without it, they end exactly above the details.</summary>
        private const double ItemMargin = 8;
        /// <summary>Five entries of 40 with a distance of 6 (style SimulationItem).</summary>
        private const double MaxListHeight = 5 * 46;

        /// <summary>The list is above the details instead of beside them; set by the panel itself.</summary>
        public static readonly DependencyProperty IsListAboveProperty = DependencyProperty.Register("IsListAbove", typeof(bool), typeof(ListDetailsPanel));

        public bool IsListAbove { get { return (bool)GetValue(IsListAboveProperty); } set { SetValue(IsListAboveProperty, value); } }

        public static bool IsStacked(double width)
        {
            return width < ListWidth + ColumnGap + MinDetailsWidth;
        }

        protected override Size MeasureOverride(Size available)
        {
            UIElement list = InternalChildren[0], details = InternalChildren[1], buttons = InternalChildren[2];
            // Before the details are measured, as their size depends on it
            IsListAbove = IsStacked(available.Width);
            buttons.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (IsStacked(available.Width))
            {
                list.Measure(new Size(available.Width + ItemMargin, MaxListHeight));
                details.Measure(new Size(available.Width, double.PositiveInfinity));
                return new Size(Math.Min(available.Width, details.DesiredSize.Width), DetailsTop + details.DesiredSize.Height);
            }
            details.Measure(new Size(available.Width - ListWidth - ColumnGap, double.PositiveInfinity));
            list.Measure(new Size(ListWidth, ListHeight));
            return new Size(ListWidth + ColumnGap + details.DesiredSize.Width, Math.Max(details.DesiredSize.Height, buttons.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size final)
        {
            UIElement list = InternalChildren[0], details = InternalChildren[1], buttons = InternalChildren[2];
            var size = buttons.DesiredSize;
            if (IsStacked(final.Width))
            {
                list.Arrange(new Rect(0, 0, final.Width + ItemMargin, list.DesiredSize.Height));
                buttons.Arrange(new Rect(0, ButtonsTop, size.Width, size.Height));
                details.Arrange(new Rect(0, DetailsTop, final.Width, details.DesiredSize.Height));
                return final;
            }
            list.Arrange(new Rect(0, 0, ListWidth, ListHeight));
            // In line with the lowest fields of the details
            buttons.Arrange(new Rect(0, Math.Max(0, details.DesiredSize.Height - DetailsMargin - size.Height), size.Width, size.Height));
            details.Arrange(new Rect(ListWidth + ColumnGap, 0, final.Width - ListWidth - ColumnGap, details.DesiredSize.Height));
            return final;
        }

        /// <summary>Beside the details: the space above the buttons.</summary>
        private double ListHeight
        {
            get { return Math.Max(0, InternalChildren[1].DesiredSize.Height - DetailsMargin - InternalChildren[2].DesiredSize.Height - ButtonGap); }
        }

        /// <summary>Above the details: the last entry already has a distance of 6.</summary>
        private double ButtonsTop
        {
            get { return InternalChildren[0].DesiredSize.Height > 0 ? InternalChildren[0].DesiredSize.Height + ButtonGap - 6 : 0; }
        }

        private double DetailsTop
        {
            get { return ButtonsTop + InternalChildren[2].DesiredSize.Height + RowGap; }
        }
    }
}
