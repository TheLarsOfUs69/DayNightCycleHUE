using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace User.SimDaylightPlugin
{
    /// <summary>
    /// Grid with names, sliders and values, whose last child is a bar with steps. The bar begins where the sliders begin; if there is not enough space beside
    /// the names, it is in the row below its own name, which is the last one and otherwise empty.
    /// </summary>
    public sealed class StepsGrid : Grid
    {
        private const double RowBelow = 32;

        protected override Size MeasureOverride(Size available)
        {
            var endless = new Size(double.PositiveInfinity, double.PositiveInfinity);
            var children = InternalChildren.Cast<UIElement>().ToList();
            var steps = children.Last();
            var names = children.Where(c => c != steps && GetColumn(c) == 0).ToList();
            foreach (var c in names) { c.Measure(endless); }
            steps.Measure(endless);
            // The name of the steps with its info symbol covers all columns, so that it does not move the sliders.
            var left = names.Where(c => GetColumnSpan(c) == 1).Max(c => c.DesiredSize.Width);
            var isBelow = names.Any(c => c.DesiredSize.Width > left) || left + steps.DesiredSize.Width > available.Width;
            var last = RowDefinitions.Count - 1;
            Place(steps, isBelow ? last : last - 1, isBelow ? 0 : 1);
            var height = isBelow ? RowBelow : 0;
            if (RowDefinitions[last].Height.Value != height) { RowDefinitions[last].Height = new GridLength(height); }
            return base.MeasureOverride(available);
        }

        private void Place(UIElement steps, int row, int column)
        {
            if (GetRow(steps) != row) { SetRow(steps, row); }
            if (GetColumn(steps) != column) { SetColumn(steps, column); }
            if (GetColumnSpan(steps) != ColumnDefinitions.Count - column) { SetColumnSpan(steps, ColumnDefinitions.Count - column); }
        }
    }
}