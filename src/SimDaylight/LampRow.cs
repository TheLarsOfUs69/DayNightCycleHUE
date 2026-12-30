using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace User.SimDaylightPlugin
{
    public enum LampPart { Dot, Kind, Name, Edit, Flash, Use, Speed, Remove, HeadName, HeadUse, HeadSpeed, InfoUse, InfoSpeed }

    /// <summary>
    /// Row of a Govee light with its settings. The parts have the same position in all rows, as the width of the name is given from outside (that of the
    /// longest one) and all others have the same content. The first row also has the headings. If there is not enough space, use and speed are in a second
    /// line without headings, or in one line each. The first row then has the info symbols of the headings behind use and speed.
    /// </summary>
    public sealed class LampRow : Panel
    {
        private const double MinHeightOfLine = 34;

        public static readonly DependencyProperty NameWidthProperty = DependencyProperty.Register(nameof(NameWidth), typeof(double), typeof(LampRow),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));
        public static readonly DependencyProperty IsFirstProperty = DependencyProperty.Register(nameof(IsFirst), typeof(bool), typeof(LampRow),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure));
        public static readonly DependencyProperty PartProperty = DependencyProperty.RegisterAttached("Part", typeof(LampPart), typeof(LampRow));

        public double NameWidth { get { return (double)GetValue(NameWidthProperty); } set { SetValue(NameWidthProperty, value); } }
        public bool IsFirst { get { return (bool)GetValue(IsFirstProperty); } set { SetValue(IsFirstProperty, value); } }
        public static LampPart GetPart(DependencyObject o) { return (LampPart)o.GetValue(PartProperty); }
        public static void SetPart(DependencyObject o, LampPart value) { o.SetValue(PartProperty, value); }

        /// <summary>1: everything in one line; 2: use and speed below the name; 3: one line each.</summary>
        public int Lines { get; private set; } = 1;

        private double _name, _indent, _head, _line;

        private UIElement Child(LampPart part)
        {
            return InternalChildren.Cast<UIElement>().First(c => GetPart(c) == part);
        }

        private double WidthOf(params LampPart[] parts)
        {
            return parts.Sum(p => Child(p).DesiredSize.Width);
        }

        protected override Size MeasureOverride(Size available)
        {
            var endless = new Size(double.PositiveInfinity, double.PositiveInfinity);
            foreach (UIElement child in InternalChildren)
            {
                if (GetPart(child) != LampPart.Name) { child.Measure(endless); }
            }
            var width = available.Width;
            var buttons = WidthOf(LampPart.Dot, LampPart.Kind, LampPart.Edit, LampPart.Flash, LampPart.Remove);
            double use = WidthOf(LampPart.Use), speed = WidthOf(LampPart.Speed);
            // All rows keep the space for the symbols, so that they stay in line.
            double useInfo = use + WidthOf(LampPart.InfoUse), speedInfo = speed + WidthOf(LampPart.InfoSpeed);
            Lines = NameWidth + buttons + use + speed <= width ? 1 : useInfo + speedInfo <= width ? 2 : 3;
            _name = Math.Max(0, Math.Min(NameWidth, width - buttons));
            _indent = Math.Max(0, Math.Min(WidthOf(LampPart.Dot), width - (Lines == 2 ? useInfo + speedInfo : Math.Max(useInfo, speedInfo))));
            Child(LampPart.Name).Measure(new Size(_name, double.PositiveInfinity));

            foreach (var info in new[] { LampPart.InfoUse, LampPart.InfoSpeed }.Select(Child))
            {
                var visibility = IsFirst && Lines > 1 ? Visibility.Visible : Visibility.Hidden;
                if (info.Visibility != visibility) { info.Visibility = visibility; }
            }
            _head = 0;
            foreach (var head in new[] { LampPart.HeadName, LampPart.HeadUse, LampPart.HeadSpeed }.Select(Child))
            {
                var visibility = IsFirst && Lines == 1 ? Visibility.Visible : Visibility.Collapsed;
                if (head.Visibility != visibility)
                {
                    head.Visibility = visibility;
                    head.Measure(endless);
                }
                _head = Math.Max(_head, head.DesiredSize.Height);
            }
            _line = Math.Max(MinHeightOfLine, InternalChildren.Cast<UIElement>().Where(c => GetPart(c) < LampPart.HeadName).Max(c => c.DesiredSize.Height));
            return new Size(Math.Min(width, Lines == 1 ? _name + buttons + use + speed : width), _head + Lines * _line);
        }

        protected override Size ArrangeOverride(Size final)
        {
            double x = 0, y = _head;
            Action<LampPart> place = part =>
            {
                var width = part == LampPart.Name ? _name : WidthOf(part);
                Child(part).Arrange(new Rect(x, y, width, _line));
                x += width;
            };
            Action<LampPart> head = part => Child(part).Arrange(new Rect(x, 0, WidthOf(part), _head));
            Action<LampPart> info = part =>
            {
                if (Lines > 1) { place(part); }
                else { Child(part).Arrange(new Rect()); }
            };
            Action nextLine = () =>
            {
                x = _indent;
                y += _line;
            };

            place(LampPart.Dot);
            place(LampPart.Kind);
            head(LampPart.HeadName);
            place(LampPart.Name);
            place(LampPart.Edit);
            place(LampPart.Flash);
            if (Lines > 1)
            {
                place(LampPart.Remove);
                nextLine();
            }
            head(LampPart.HeadUse);
            place(LampPart.Use);
            info(LampPart.InfoUse);
            if (Lines > 2) { nextLine(); }
            head(LampPart.HeadSpeed);
            place(LampPart.Speed);
            info(LampPart.InfoSpeed);
            if (Lines == 1) { place(LampPart.Remove); }
            return final;
        }
    }
}
