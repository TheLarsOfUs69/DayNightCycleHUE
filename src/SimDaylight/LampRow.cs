using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace User.SimDaylightPlugin
{
    public enum LampPart { Select, Dot, Name, Edit, Flash, Speed, Maximum, Value, Remove, HeadName, HeadSpeed, HeadMaximum }

    /// <summary>
    /// Row of a light with its settings. The parts have the same position in all rows, as the width of the name is given from outside (that of the longest one)
    /// and all others have the same content. The first row also has the headings. If there is not enough space, speed and brightness are in a second line without
    /// headings, or in two lines if the slider would get too short. Parts that do not exist are left out.
    /// </summary>
    public sealed class LampRow : Panel
    {
        private const double MaxSlider = 250, MinSlider = 110, SmallestSlider = 70;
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

        /// <summary>Speed and brightness are in a second line.</summary>
        public bool IsNarrow { get; private set; }

        /// <summary>The brightness has a line of its own.</summary>
        private bool _isSplit;
        private double _name, _slider, _indent, _head, _line, _second;

        private UIElement Child(LampPart part)
        {
            return InternalChildren.Cast<UIElement>().FirstOrDefault(c => GetPart(c) == part);
        }

        private double WidthOf(params LampPart[] parts)
        {
            return parts.Select(Child).Where(c => c != null).Sum(c => c.DesiredSize.Width);
        }

        private double HeightOf(params LampPart[] parts)
        {
            return parts.Select(Child).Where(c => c != null).Select(c => c.DesiredSize.Height).DefaultIfEmpty(0).Max();
        }

        protected override Size MeasureOverride(Size available)
        {
            var endless = new Size(double.PositiveInfinity, double.PositiveInfinity);
            foreach (UIElement child in InternalChildren)
            {
                if (GetPart(child) != LampPart.Name && GetPart(child) != LampPart.Maximum) { child.Measure(endless); }
            }
            var width = available.Width;
            var before = WidthOf(LampPart.Select, LampPart.Dot);
            var buttons = WidthOf(LampPart.Edit, LampPart.Flash, LampPart.Remove);
            var settings = WidthOf(LampPart.Speed, LampPart.Value);
            var free = width - before - buttons - settings;
            IsNarrow = Child(LampPart.Speed) != null && NameWidth + MinSlider > free;
            if (IsNarrow)
            {
                _name = Math.Max(0, Math.Min(NameWidth, width - before - buttons));
                _isSplit = width - settings < MinSlider;
                var row = _isSplit ? WidthOf(LampPart.Speed) : settings + MinSlider;
                _indent = Math.Max(0, Math.Min(before, width - row));
                _slider = Math.Max(0, Math.Min(MaxSlider, width - _indent - (_isSplit ? WidthOf(LampPart.Value) : settings)));
            }
            else
            {
                _name = Math.Max(0, Math.Min(NameWidth, free - SmallestSlider));
                _slider = Math.Max(0, Math.Min(MaxSlider, free - _name));
            }
            Child(LampPart.Name).Measure(new Size(_name, double.PositiveInfinity));
            Child(LampPart.Maximum).Measure(new Size(_slider, double.PositiveInfinity));

            var hasHead = IsFirst && !IsNarrow;
            _head = 0;
            foreach (var part in new[] { LampPart.HeadName, LampPart.HeadSpeed, LampPart.HeadMaximum })
            {
                var head = Child(part);
                if (head == null) { continue; }
                var visibility = hasHead ? Visibility.Visible : Visibility.Collapsed;
                if (head.Visibility != visibility)
                {
                    head.Visibility = visibility;
                    head.Measure(endless);
                }
                _head = Math.Max(_head, head.DesiredSize.Height);
            }
            var first = HeightOf(LampPart.Select, LampPart.Dot, LampPart.Name, LampPart.Edit, LampPart.Flash, LampPart.Remove);
            var second = HeightOf(LampPart.Speed, LampPart.Maximum, LampPart.Value);
            _line = Math.Max(MinHeightOfLine, IsNarrow ? first : Math.Max(first, second));
            _second = IsNarrow ? Math.Max(MinHeightOfLine, second) : 0;
            var used = IsNarrow ? width : before + _name + buttons + settings + _slider;
            return new Size(Math.Min(width, used), _head + _line + (IsNarrow && _isSplit ? 2 : 1) * _second);
        }

        protected override Size ArrangeOverride(Size final)
        {
            double x = 0, y = _head, height = _line;
            Action<LampPart, double> place = (part, width) =>
            {
                var child = Child(part);
                if (child == null) { return; }
                child.Arrange(new Rect(x, y, width, height));
                x += width;
            };
            Action<LampPart> head = part =>
            {
                var child = Child(part);
                if (child != null) { child.Arrange(new Rect(x, 0, child.DesiredSize.Width, _head)); }
            };
            Action<LampPart> fixedPart = part => place(part, WidthOf(part));

            fixedPart(LampPart.Select);
            fixedPart(LampPart.Dot);
            head(LampPart.HeadName);
            place(LampPart.Name, _name);
            fixedPart(LampPart.Edit);
            fixedPart(LampPart.Flash);
            if (IsNarrow)
            {
                fixedPart(LampPart.Remove);
                x = _indent;
                y += _line;
                height = _second;
            }
            head(LampPart.HeadSpeed);
            fixedPart(LampPart.Speed);
            if (IsNarrow && _isSplit)
            {
                x = _indent;
                y += _second;
            }
            head(LampPart.HeadMaximum);
            place(LampPart.Maximum, _slider);
            fixedPart(LampPart.Value);
            if (!IsNarrow) { fixedPart(LampPart.Remove); }
            return final;
        }
    }
}
