using System;
using System.Windows;
using System.Windows.Controls;

namespace User.DayNightCycleHuePlugin
{
    /// <summary>
    /// The settings for sunrise (first child) and sunset (second child), which always use the whole width: the fields keep their size,
    /// only the gaps between them grow. If there is not enough space, sunset is below sunrise.
    /// </summary>
    public sealed class SunGroupsPanel : Panel
    {
        /// <summary>Four fields of 62.</summary>
        private const double FieldsWidth = 4 * 62;
        private const double MinFieldGap = 14;
        /// <summary>The gap between the groups compared to the one between the fields, so that they remain two groups in any width.</summary>
        private const double GroupGapFactor = 1.5;
        private const double RowGap = 20;

        /// <summary>Gap between the fields if both groups are side by side: each group has three of them.</summary>
        private static double FieldGap(double width)
        {
            return (width - 2 * FieldsWidth) / (6 + GroupGapFactor);
        }

        private static bool IsSideBySide(double width)
        {
            return FieldGap(width) >= MinFieldGap;
        }

        private static double GroupWidth(double width)
        {
            return IsSideBySide(width) ? FieldsWidth + 3 * FieldGap(width) : width;
        }

        protected override Size MeasureOverride(Size available)
        {
            UIElement sunrise = InternalChildren[0], sunset = InternalChildren[1];
            var size = new Size(GroupWidth(available.Width), double.PositiveInfinity);
            sunrise.Measure(size);
            sunset.Measure(size);
            double first = sunrise.DesiredSize.Height, second = sunset.DesiredSize.Height;
            return IsSideBySide(available.Width)
                ? new Size(available.Width, Math.Max(first, second))
                : new Size(Math.Max(sunrise.DesiredSize.Width, sunset.DesiredSize.Width), first + RowGap + second);
        }

        protected override Size ArrangeOverride(Size final)
        {
            UIElement sunrise = InternalChildren[0], sunset = InternalChildren[1];
            var width = GroupWidth(final.Width);
            sunrise.Arrange(new Rect(0, 0, width, sunrise.DesiredSize.Height));
            sunset.Arrange(IsSideBySide(final.Width)
                ? new Rect(final.Width - width, 0, width, sunset.DesiredSize.Height)
                : new Rect(0, sunrise.DesiredSize.Height + RowGap, width, sunset.DesiredSize.Height));
            return final;
        }
    }
}
