using System;
using System.Windows;
using System.Windows.Controls;

namespace User.SimDaylightPlugin
{
    /// <summary>
    /// The Hue lights: room and below it the plugs on the left, a line and the lights on the right. In a narrow window, room and lights stay together and the
    /// plugs are at the end. Children in this order: room, plugs, line, lights.
    /// </summary>
    public sealed class RoomLightsPanel : Panel
    {
        private const double MinWidthSideBySide = 800;
        private const double Gap = 41;
        private const double RowGap = 18;

        private static bool IsSideBySide(double width)
        {
            return width >= MinWidthSideBySide;
        }

        protected override Size MeasureOverride(Size available)
        {
            var isWide = IsSideBySide(available.Width);
            var part = new Size(isWide ? (available.Width - Gap) / 2 : available.Width, double.PositiveInfinity);
            UIElement room = InternalChildren[0], plugs = InternalChildren[1], line = InternalChildren[2], lights = InternalChildren[3];
            room.Measure(part);
            plugs.Measure(part);
            lights.Measure(part);
            var left = room.DesiredSize.Height + Below(plugs);
            var height = isWide ? Math.Max(left, lights.DesiredSize.Height) : left + RowGap + lights.DesiredSize.Height;
            line.Measure(new Size(1, height));
            return new Size(available.Width, height);
        }

        private static double Below(UIElement part)
        {
            return part.Visibility == Visibility.Collapsed ? 0 : RowGap + part.DesiredSize.Height;
        }

        protected override Size ArrangeOverride(Size final)
        {
            var isWide = IsSideBySide(final.Width);
            var width = isWide ? (final.Width - Gap) / 2 : final.Width;
            UIElement room = InternalChildren[0], plugs = InternalChildren[1], line = InternalChildren[2], lights = InternalChildren[3];
            var top = room.DesiredSize.Height;
            room.Arrange(new Rect(0, 0, width, top));
            if (isWide)
            {
                plugs.Arrange(new Rect(0, top + RowGap, width, plugs.DesiredSize.Height));
                line.Arrange(new Rect(width + Math.Floor(Gap / 2), 0, 1, final.Height));
                lights.Arrange(new Rect(width + Gap, 0, width, final.Height));
                return final;
            }
            line.Arrange(new Rect());
            lights.Arrange(new Rect(0, top + RowGap, width, lights.DesiredSize.Height));
            plugs.Arrange(new Rect(0, top + 2 * RowGap + lights.DesiredSize.Height, width, plugs.DesiredSize.Height));
            return final;
        }
    }
}