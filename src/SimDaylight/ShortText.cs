using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace User.SimDaylightPlugin
{
    /// <summary>Text that ends with "..." if there is not enough space. Only then, a tooltip shows all of it, above the hint if there is one.</summary>
    public sealed class ShortText : TextBlock
    {
        static ShortText()
        {
            // The width may stay the same with another text.
            TextProperty.OverrideMetadata(typeof(ShortText), new FrameworkPropertyMetadata((d, e) => { if (((ShortText)d).IsLoaded) { ((ShortText)d).Update(); } }));
        }

        public static readonly DependencyProperty HintProperty = DependencyProperty.Register(nameof(Hint), typeof(string), typeof(ShortText),
            new PropertyMetadata((d, e) => ((ShortText)d).ShowTip()));

        /// <summary>Explanation in the tooltip, see <see cref="HintText"/>.</summary>
        public string Hint { get { return (string)GetValue(HintProperty); } set { SetValue(HintProperty, value); } }

        public ShortText()
        {
            TextTrimming = TextTrimming.CharacterEllipsis;
            SizeChanged += (s, e) => Update();
        }

        public bool IsShortened { get; private set; }

        /// <summary>Also the text of a link within, which is not part of <see cref="TextBlock.Text"/>.</summary>
        internal string FullText { get { return new TextRange(ContentStart, ContentEnd).Text; } }

        private void Update()
        {
            var full = new TextBlock { Text = FullText, FontFamily = FontFamily, FontSize = FontSize, FontWeight = FontWeight };
            TextOptions.SetTextFormattingMode(full, TextOptions.GetTextFormattingMode(this));
            full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            IsShortened = ActualWidth < full.DesiredSize.Width - 1;
            ShowTip();
        }

        private void ShowTip()
        {
            ToolTip = !IsShortened ? Hint : string.IsNullOrEmpty(Hint) ? FullText : FullText + "\n" + Hint;
        }
    }

    /// <summary>A text (first child), or a symbol (second child) if there is not enough space for the text.</summary>
    public sealed class TextOrSymbol : Panel
    {
        public bool ShowsSymbol { get; private set; }

        protected override Size MeasureOverride(Size available)
        {
            UIElement text = InternalChildren[0], symbol = InternalChildren[1];
            foreach (UIElement child in InternalChildren) { child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); }
            ShowsSymbol = text.DesiredSize.Width > available.Width;
            text.Opacity = ShowsSymbol ? 0 : 1;
            symbol.Opacity = ShowsSymbol ? 1 : 0;
            symbol.IsHitTestVisible = ShowsSymbol;
            // The same height in both cases, so that the button keeps its size
            return new Size(ShowsSymbol ? symbol.DesiredSize.Width : text.DesiredSize.Width, text.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size final)
        {
            foreach (UIElement child in InternalChildren)
            {
                var size = child.DesiredSize;
                child.Arrange(new Rect((final.Width - size.Width) / 2, (final.Height - size.Height) / 2, size.Width, size.Height));
            }
            return final;
        }
    }
}
