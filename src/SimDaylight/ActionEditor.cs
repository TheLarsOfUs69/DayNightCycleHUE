using System;
using System.Collections.Specialized;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SimHub.Plugins.UI;

namespace User.SimDaylightPlugin
{
    /// <summary>
    /// SimHub's editor to assign a button to an action. SimHub gives the text always 40 % of the width; here, it gets what it needs, and the assigned buttons
    /// follow directly behind it, or below it if they would be cut off. If a later SimHub has another structure, its own layout stays.
    /// </summary>
    public static class ActionEditor
    {
        /// <summary>Share of the width for the text at most, so that the names of the assigned buttons keep enough space.</summary>
        internal const double MaxTextShare = 0.6;

        public static ControlsEditor Create(string action, string text)
        {
            var editor = new ControlsEditor { ActionName = action, FriendlyName = text };
            // Its parts come from a template that is only applied when it is shown.
            RoutedEventHandler loaded = null;
            loaded = (sender, e) =>
            {
                editor.Loaded -= loaded;
                Arrange(GridOf(editor));
            };
            editor.Loaded += loaded;
            return editor;
        }

        private static void Arrange(Grid grid)
        {
            if (grid == null) { return; }
            var column = grid.ColumnDefinitions[0];
            // The width of the grid does not depend on its columns, as it always fills the card.
            Action limit = () => column.MaxWidth = Math.Floor(grid.ActualWidth * MaxTextShare);
            column.Width = GridLength.Auto;
            grid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
            limit();
            var buttons = grid.Children.OfType<ItemsControl>().FirstOrDefault();
            if (buttons == null || grid.RowDefinitions.Count > 0)
            {
                grid.SizeChanged += (sender, e) => { if (e.WidthChanged) { limit(); } };
                return;
            }
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            // Only after the layout, as the width of the text and the new entries are not known before
            Action place = () => grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => PlaceButtons(grid, buttons)));
            grid.SizeChanged += (sender, e) =>
            {
                if (!e.WidthChanged) { return; }
                limit();
                place();
            };
            ((INotifyCollectionChanged)buttons.Items).CollectionChanged += (sender, e) => place();
            place();
        }

        private static void PlaceButtons(Grid grid, ItemsControl buttons)
        {
            buttons.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var isBelow = buttons.HasItems && buttons.DesiredSize.Width > grid.ActualWidth - grid.ColumnDefinitions[0].ActualWidth;
            Grid.SetRow(buttons, isBelow ? 1 : 0);
            Grid.SetColumn(buttons, isBelow ? 0 : 1);
            Grid.SetColumnSpan(buttons, isBelow ? 2 : 1);
            buttons.InvalidateMeasure();
            grid.InvalidateMeasure();
        }

        /// <summary>Null if the structure is not the expected one.</summary>
        internal static Grid GridOf(ControlsEditor editor)
        {
            var border = VisualTreeHelper.GetChildrenCount(editor) == 0 ? null : VisualTreeHelper.GetChild(editor, 0) as Border;
            var grid = border == null ? null : border.Child as Grid;
            return grid != null && grid.ColumnDefinitions.Count == 2 ? grid : null;
        }
    }
}
