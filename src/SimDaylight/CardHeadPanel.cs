using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace User.SimDaylightPlugin
{
    /// <summary>
    /// First row of a card: symbol, heading, note, extra, info and, as the last child, the controls at the right end with a distance of at least 10.
    /// If there is not enough space, only the heading (second child) gets shorter.
    /// </summary>
    public sealed class CardHeadPanel : Panel
    {
        private const double Gap = 10;

        private UIElement Heading { get { return InternalChildren[1]; } }
        private UIElement Actions { get { return InternalChildren[InternalChildren.Count - 1]; } }
        private double ActionsWidth { get { return Actions.DesiredSize.Width > 0 ? Actions.DesiredSize.Width + Gap : 0; } }

        protected override Size MeasureOverride(Size available)
        {
            var children = InternalChildren.Cast<UIElement>().ToList();
            foreach (var child in children) { child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); }
            var others = children.Where(c => c != Heading && c != Actions).Sum(c => c.DesiredSize.Width) + ActionsWidth;
            if (others + Heading.DesiredSize.Width > available.Width)
            {
                Heading.Measure(new Size(Math.Max(0, available.Width - others), double.PositiveInfinity));
            }
            return new Size(Math.Min(available.Width, others + Heading.DesiredSize.Width), children.Max(c => c.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size final)
        {
            var left = 0.0;
            foreach (UIElement child in InternalChildren)
            {
                var width = child.DesiredSize.Width;
                child.Arrange(new Rect(child == Actions ? Math.Max(0, final.Width - width) : left, 0, width, final.Height));
                left += width;
            }
            return final;
        }
    }

    /// <summary>
    /// Content (first child) with a button at the right end of its last row (second child). If the content would get too narrow, the button is below it.
    /// </summary>
    public sealed class ContentButtonPanel : Panel
    {
        /// <summary>The button is below narrower content.</summary>
        public double MinContentWidth { get; set; } = 240;
        private const double ColumnGap = 12;
        private const double RowGap = 10;

        private bool IsBeside(double width)
        {
            return width - ColumnGap - InternalChildren[1].DesiredSize.Width >= MinContentWidth;
        }

        protected override Size MeasureOverride(Size available)
        {
            UIElement content = InternalChildren[0], button = InternalChildren[1];
            button.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var beside = IsBeside(available.Width);
            content.Measure(new Size(beside ? available.Width - ColumnGap - button.DesiredSize.Width : available.Width, double.PositiveInfinity));
            return new Size(available.Width, beside
                ? Math.Max(content.DesiredSize.Height, button.DesiredSize.Height)
                : content.DesiredSize.Height + RowGap + button.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size final)
        {
            UIElement content = InternalChildren[0], button = InternalChildren[1];
            var size = button.DesiredSize;
            var beside = IsBeside(final.Width);
            content.Arrange(new Rect(0, 0, beside ? final.Width - ColumnGap - size.Width : final.Width, beside ? final.Height : content.DesiredSize.Height));
            button.Arrange(new Rect(beside ? final.Width - size.Width : 0, final.Height - size.Height, size.Width, size.Height));
            return final;
        }
    }
}
