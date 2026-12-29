using System;
using System.Windows;
using System.Windows.Controls;

namespace User.DayNightCycleHuePlugin
{
    /// <summary>
    /// The settings for sunrise (first child) and sunset (second child) below the chart. The fields keep their size, the gaps grow with the width up to
    /// a limit. In a wide window, sunset starts in the middle of the chart. If there is not enough space, sunset is below sunrise.
    /// </summary>
    public sealed class SunGroupsPanel : Panel
    {
        /// <summary>Four fields of 62.</summary>
        private const double FieldsWidth = 4 * 62;
        private const double MinFieldGap = 10;
        private const double MaxFieldGap = 30;
        private const double MinGroupGap = 25;
        private const double MaxGroupGap = 50;
        private const double RowGap = 20;
        /// <summary>Width of both groups with the smallest and the largest gaps: each group has three of them.</summary>
        private const double MinWidthSideBySide = 2 * FieldsWidth + 6 * MinFieldGap + MinGroupGap;
        private const double MaxWidthSideBySide = 2 * FieldsWidth + 6 * MaxFieldGap + MaxGroupGap;

        private static bool IsSideBySide(double width)
        {
            return width >= MinWidthSideBySide;
        }

        /// <summary>0 with the smallest gaps, 1 with the largest ones.</summary>
        private static double Growth(double width)
        {
            return Math.Min(1, (width - MinWidthSideBySide) / (MaxWidthSideBySide - MinWidthSideBySide));
        }

        private static double GroupWidth(double width)
        {
            return IsSideBySide(width)
                ? FieldsWidth + 3 * (MinFieldGap + Growth(width) * (MaxFieldGap - MinFieldGap))
                : Math.Min(width, FieldsWidth + 3 * MaxFieldGap);
        }

        /// <summary>Side by side: after the gap, or in the middle as soon as this is further away.</summary>
        private static double SunsetLeft(double width)
        {
            var nearest = GroupWidth(width) + MinGroupGap + Growth(width) * (MaxGroupGap - MinGroupGap);
            return Growth(width) < 1 ? nearest : Math.Max(nearest, width / 2);
        }

        protected override Size MeasureOverride(Size available)
        {
            UIElement sunrise = InternalChildren[0], sunset = InternalChildren[1];
            var size = new Size(GroupWidth(available.Width), double.PositiveInfinity);
            sunrise.Measure(size);
            sunset.Measure(size);
            double first = sunrise.DesiredSize.Height, second = sunset.DesiredSize.Height;
            return IsSideBySide(available.Width)
                ? new Size(SunsetLeft(available.Width) + size.Width, Math.Max(first, second))
                : new Size(Math.Max(sunrise.DesiredSize.Width, sunset.DesiredSize.Width), first + RowGap + second);
        }

        protected override Size ArrangeOverride(Size final)
        {
            UIElement sunrise = InternalChildren[0], sunset = InternalChildren[1];
            var width = GroupWidth(final.Width);
            sunrise.Arrange(new Rect(0, 0, width, sunrise.DesiredSize.Height));
            sunset.Arrange(IsSideBySide(final.Width)
                ? new Rect(SunsetLeft(final.Width), 0, width, sunset.DesiredSize.Height)
                : new Rect(0, sunrise.DesiredSize.Height + RowGap, width, sunset.DesiredSize.Height));
            return final;
        }
    }
}
