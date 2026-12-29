using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace User.SimDaylightPlugin
{
    /// <summary>
    /// The live values at the top: connection, sim, time, brightness and color of the light. If there is not enough space, the last three are in a second row
    /// and the first two share the first one.
    /// </summary>
    public sealed class StatusPanel : Panel
    {
        /// <summary>Room for the longest state of the connection and for a usual name of a sim, with the distance to the next column.</summary>
        private const double MinBridgeWidth = 226;
        private const double MinSimWidth = 126;
        private const double Gap = 10;
        private const double RowGap = 10;

        public StatusPanel()
        {
            Loaded += (s, e) => MeasureAgain();
        }

        /// <summary>After a change of the language: the texts are measured, but the columns around them would keep their old width.</summary>
        public void MeasureAgain()
        {
            foreach (UIElement child in InternalChildren) { child.InvalidateMeasure(); }
            InvalidateMeasure();
        }

        private double Wanted(int index)
        {
            return Math.Ceiling(InternalChildren[index].DesiredSize.Width);
        }

        private bool IsOneRow(double width)
        {
            return width >= MinBridgeWidth + MinSimWidth + Wanted(2) + Gap + Wanted(3) + Gap + Wanted(4);
        }

        /// <summary>Left edges of the five columns in one row: equal shares, unless a column needs more.</summary>
        private double[] Columns(double width)
        {
            var needed = new[] { MinBridgeWidth, MinSimWidth, Wanted(2) + Gap, Wanted(3) + Gap };
            var isFixed = new bool[4];
            var share = 0.0;
            for (var changed = true; changed;)
            {
                changed = false;
                var rest = width - Wanted(4) - needed.Where((n, i) => isFixed[i]).Sum();
                share = rest / Math.Max(1, isFixed.Count(f => !f));
                for (var i = 0; i < 4; i++)
                {
                    if (!isFixed[i] && needed[i] > share) { isFixed[i] = changed = true; }
                }
            }
            var left = new double[5];
            for (var i = 0; i < 4; i++) { left[i + 1] = left[i] + (isFixed[i] ? needed[i] : share); }
            left[4] = width - Wanted(4);
            return left;
        }

        private static double BridgeWidth(double width)
        {
            return Math.Max(width / 2, Math.Min(MinBridgeWidth, width * 0.69));
        }

        protected override Size MeasureOverride(Size available)
        {
            for (var i = 2; i < 5; i++) { InternalChildren[i].Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); }
            var width = available.Width;
            double bridge, sim;
            var oneRow = IsOneRow(width);
            if (oneRow)
            {
                var left = Columns(width);
                bridge = left[1];
                sim = left[2] - left[1];
            }
            else
            {
                bridge = BridgeWidth(width);
                sim = width - bridge;
            }
            InternalChildren[0].Measure(new Size(bridge, double.PositiveInfinity));
            InternalChildren[1].Measure(new Size(sim, double.PositiveInfinity));
            double first = Height(0, 2), second = Height(2, 5);
            return new Size(width, oneRow ? Math.Max(first, second) : first + RowGap + second);
        }

        private new double Height(int from, int to)
        {
            return Enumerable.Range(from, to - from).Max(i => InternalChildren[i].DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size final)
        {
            var width = final.Width;
            if (IsOneRow(width))
            {
                var left = Columns(width);
                for (var i = 0; i < 5; i++) { InternalChildren[i].Arrange(new Rect(left[i], 0, (i < 4 ? left[i + 1] : width) - left[i], final.Height)); }
                return final;
            }
            var bridge = BridgeWidth(width);
            double first = Height(0, 2), second = Height(2, 5);
            InternalChildren[0].Arrange(new Rect(0, 0, bridge, first));
            InternalChildren[1].Arrange(new Rect(bridge, 0, width - bridge, first));
            // The brightness is below the sim, unless the color needs the space.
            var color = Math.Max(0, width - Wanted(4));
            var brightness = Math.Max(Wanted(2) + Gap, Math.Min(bridge, color - Gap - Wanted(3)));
            InternalChildren[2].Arrange(new Rect(0, first + RowGap, Wanted(2), second));
            InternalChildren[3].Arrange(new Rect(brightness, first + RowGap, Wanted(3), second));
            InternalChildren[4].Arrange(new Rect(color, first + RowGap, Wanted(4), second));
            return final;
        }
    }
}
