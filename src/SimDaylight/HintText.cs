using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace User.SimDaylightPlugin
{
    /// <summary>
    /// Text with a small, raised info symbol behind it. The hint appears as a tooltip over both of them and the gap in between, also while the setting is
    /// disabled. Without enough space, only the text gets shorter; the tooltip then begins with all of it. Without a hint, there is no symbol. With an empty
    /// text, the symbol is alone, centered and has a bigger area for the mouse.
    /// </summary>
    public sealed class HintText : Control
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(HintText));
        public static readonly DependencyProperty HintProperty = DependencyProperty.Register(nameof(Hint), typeof(string), typeof(HintText));
        public static readonly DependencyProperty TextStyleProperty = DependencyProperty.Register(nameof(TextStyle), typeof(Style), typeof(HintText));

        public string Text { get { return (string)GetValue(TextProperty); } set { SetValue(TextProperty, value); } }
        public string Hint { get { return (string)GetValue(HintProperty); } set { SetValue(HintProperty, value); } }
        /// <summary>Style of the text, e.g. the one of a subheading.</summary>
        public Style TextStyle { get { return (Style)GetValue(TextStyleProperty); } set { SetValue(TextStyleProperty, value); } }

        internal ShortText Caption { get; private set; }
        internal FrameworkElement Symbol { get; private set; }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            Caption = (ShortText)GetTemplateChild("Caption");
            Symbol = (FrameworkElement)GetTemplateChild("Symbol");
            // Text and symbol do not react to the mouse themselves, so that both have one common tooltip.
            SetBinding(ToolTipProperty, new Binding(nameof(ToolTip)) { Source = Caption });
        }

        protected override Size MeasureOverride(Size available)
        {
            if (Symbol != null && Text != "")
            {
                var margin = new Thickness(SymbolGap, SymbolTop(Caption), 0, 0);
                if (Symbol.Margin != margin) { Symbol.Margin = margin; }
            }
            return base.MeasureOverride(available);
        }

        internal const double SymbolGap = 3;

        /// <summary>Halfway between the top of the line and the top of its capital letters.</summary>
        internal static double SymbolTop(TextBlock text)
        {
            var typeface = new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch);
            var capitals = Math.Round((text.FontFamily.Baseline - typeface.CapsHeight) * text.FontSize);
            return Math.Round(capitals / 2, MidpointRounding.AwayFromZero);
        }
    }

    /// <summary>Switch with a text (first child) and an info symbol (second child), raised at the first line of the text. The tooltip belongs to the whole row.</summary>
    public sealed class HintRow : Panel
    {
        protected override Size MeasureOverride(Size available)
        {
            UIElement control = InternalChildren[0], symbol = InternalChildren[1];
            symbol.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var space = HintText.SymbolGap + symbol.DesiredSize.Width;
            control.Measure(new Size(Math.Max(0, available.Width - space), available.Height));
            return new Size(control.DesiredSize.Width + space, control.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size final)
        {
            UIElement control = InternalChildren[0], symbol = InternalChildren[1];
            control.Arrange(new Rect(0, 0, control.DesiredSize.Width, final.Height));
            var text = FindText(control);
            var top = text == null ? 0 : text.TranslatePoint(new Point(), this).Y + HintText.SymbolTop(text);
            symbol.Arrange(new Rect(new Point(control.DesiredSize.Width + HintText.SymbolGap, Math.Round(top)), symbol.DesiredSize));
            return final;
        }

        private static TextBlock FindText(DependencyObject parent)
        {
            var children = Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent)).Select(i => VisualTreeHelper.GetChild(parent, i));
            return children.Select(c => c as TextBlock ?? FindText(c)).FirstOrDefault(t => t != null);
        }
    }
}
