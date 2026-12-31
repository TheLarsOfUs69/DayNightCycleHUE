using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace User.SimDaylightPlugin
{
    /// <summary>What a color field shows while a color is dragged.</summary>
    public enum ColorDrag
    {
        None,
        /// <summary>The color comes from this field.</summary>
        Source,
        /// <summary>It would be copied to this field now.</summary>
        Target,
        /// <summary>This field cannot take over "Lights off".</summary>
        Blocked,
        /// <summary>It has just got the color and shows it unchanged until the mouse has left it.</summary>
        Dropped
    }

    /// <summary>
    /// Copies a color to another field by dragging it. A click without moving the mouse still opens the color wheel. "Lights off" can only be copied to the other
    /// colors of the night.
    /// </summary>
    public partial class SettingsControl
    {
        /// <summary>Field on which the mouse button has been pressed.</summary>
        private Button _pressedField;
        private Point _pressedAt;
        /// <summary>Field whose color is being dragged; null if none is.</summary>
        private Button _dragged;
        private ColorCircle _circle;

        private IEnumerable<Button> ColorFields
        {
            get { return new[] { SunriseStartField, SunriseEndField, SunsetStartField, SunsetEndField, NightField, NightStartField, NightMiddleField, NightEndField, MenuField }; }
        }

        private void ColorField_MouseDown(object sender, MouseButtonEventArgs e)
        {
            _pressedAt = e.GetPosition(this);
            _pressedField = FieldAt(_pressedAt);
        }

        private void ColorField_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _pressedField = null;
                EndColorDrag();
                return;
            }
            var position = e.GetPosition(this);
            if (_dragged == null)
            {
                if (_pressedField == null || Math.Abs(position.X - _pressedAt.X) < SystemParameters.MinimumHorizontalDragDistance
                    && Math.Abs(position.Y - _pressedAt.Y) < SystemParameters.MinimumVerticalDragDistance) { return; }
                // The field loses the mouse, so that it is not clicked in the end.
                if (!GlowGrid.CaptureMouse()) { return; }
                BeginColorDrag(_pressedField);
            }
            MoveColorDrag(position);
        }

        private void ColorField_MouseUp(object sender, MouseButtonEventArgs e)
        {
            _pressedField = null;
            if (_dragged == null) { return; }
            DropColor(e.GetPosition(this));
            GlowGrid.ReleaseMouseCapture();
            e.Handled = true;
        }

        private void ColorField_LostCapture(object sender, MouseEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, GlowGrid)) { EndColorDrag(); }
        }

        private void ColorDrag_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) { return; }
            _pressedField = null;
            EndColorDrag();
            GlowGrid.ReleaseMouseCapture();
            e.Handled = true;
        }

        internal void BeginColorDrag(Button field)
        {
            EndColorDrag();
            _dragged = field;
            var isDark = IsDark((string)field.Tag);
            var layer = AdornerLayer.GetAdornerLayer(this) ?? AdornerLayer.GetAdornerLayer(GlowGrid);
            if (layer != null)
            {
                _circle = new ColorCircle(this, isDark ? TryFindResource("WhiteBrush") as Brush : field.Background, isDark ? TryFindResource("BlackBrush") as Brush : null);
                layer.Add(_circle);
            }
            foreach (var connection in new[] { SunriseConnection, SunsetConnection }) { DarkField.SetDrag(connection, isDark ? ColorDrag.Blocked : ColorDrag.None); }
            PreviewKeyDown += ColorDrag_KeyDown;
            ShowDrag(null);
        }

        internal void MoveColorDrag(Point position)
        {
            if (_dragged == null) { return; }
            if (_circle != null) { _circle.MoveTo(position); }
            ShowDrag(FieldAt(position));
        }

        internal void DropColor(Point position)
        {
            var source = _dragged;
            var target = FieldAt(position);
            EndColorDrag();
            if (source == null || target == null || !source.IsEnabled || !CanCopy(source, target)) { return; }
            string from = (string)source.Tag, to = (string)target.Tag;
            if (IsDark(from)) { SetDark(to, true); }
            else
            {
                SetGlowColor(to, GlowColor(from));
                SetDark(to, false);
            }
            DarkField.SetDrag(target, ColorDrag.Dropped);
            target.MouseLeave += DroppedField_MouseLeave;
        }

        private static void DroppedField_MouseLeave(object sender, MouseEventArgs e)
        {
            var field = (Button)sender;
            field.MouseLeave -= DroppedField_MouseLeave;
            if (DarkField.GetDrag(field) == ColorDrag.Dropped) { DarkField.SetDrag(field, ColorDrag.None); }
        }

        /// <summary>Ends the dragging without copying anything.</summary>
        internal void EndColorDrag()
        {
            if (_dragged == null) { return; }
            _dragged = null;
            PreviewKeyDown -= ColorDrag_KeyDown;
            if (_circle != null)
            {
                var layer = VisualTreeHelper.GetParent(_circle) as AdornerLayer;
                if (layer != null) { layer.Remove(_circle); }
                _circle = null;
            }
            foreach (var part in ColorFields.Cast<DependencyObject>().Concat(new[] { SunriseConnection, SunsetConnection })) { DarkField.SetDrag(part, ColorDrag.None); }
            GlowGrid.ClearValue(CursorProperty);
        }

        private void ShowDrag(Button over)
        {
            foreach (var field in ColorFields)
            {
                var state = ReferenceEquals(field, _dragged) ? ColorDrag.Source
                    : !CanCopy(_dragged, field) ? (field.IsEnabled ? ColorDrag.Blocked : ColorDrag.None)
                    : ReferenceEquals(field, over) ? ColorDrag.Target : ColorDrag.None;
                DarkField.SetDrag(field, state);
            }
            GlowGrid.Cursor = over != null && DarkField.GetDrag(over) == ColorDrag.Blocked ? Cursors.No : Cursors.Arrow;
        }

        private bool CanCopy(Button source, Button target)
        {
            return !ReferenceEquals(source, target) && target.IsEnabled && (!IsDark((string)source.Tag) || ((string)target.Tag).StartsWith("Night", StringComparison.Ordinal));
        }

        /// <summary>Visible and enabled color field at a position on the page.</summary>
        private Button FieldAt(Point position)
        {
            for (var hit = InputHitTest(position) as DependencyObject; hit != null && !ReferenceEquals(hit, this); hit = VisualTreeHelper.GetParent(hit))
            {
                var button = hit as Button;
                if (button != null) { return ColorFields.Contains(button) ? button : null; }
            }
            return null;
        }
    }

    /// <summary>Circle with the dragged color exactly at the mouse pointer.</summary>
    internal sealed class ColorCircle : Adorner
    {
        private const double Radius = 10;
        private readonly Brush _fill, _cross;
        private Point? _position;

        /// <param name="cross">Brush of the line for "Lights off"; null for a color.</param>
        public ColorCircle(UIElement page, Brush fill, Brush cross) : base(page)
        {
            _fill = fill;
            _cross = cross;
            IsHitTestVisible = false;
        }

        public void MoveTo(Point position)
        {
            _position = position;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (!_position.HasValue) { return; }
            var p = _position.Value;
            // The dark ring makes it visible on a bright page, too.
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(110, 0, 0, 0)), 1.5), p, Radius + 1.5, Radius + 1.5);
            dc.DrawEllipse(_fill, new Pen(Brushes.White, 2), p, Radius, Radius);
            if (_cross != null) { dc.DrawLine(new Pen(_cross, 1.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, new Point(p.X - 4.5, p.Y + 4.5), new Point(p.X + 4.5, p.Y - 4.5)); }
        }
    }
}
