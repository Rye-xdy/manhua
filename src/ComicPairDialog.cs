using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Shujian
{
    public sealed partial class ReaderWindow
    {
        void OpenPairMenu(FrameworkElement target, PlacementMode placement, bool withRotation = false)
        {
            if (comic == null || (!comicDouble && !withRotation)) return;
            int page = comicPage;
            var menu = new ContextMenu { PlacementTarget = target, Placement = placement };
            if (withRotation)
            {
                AddRotationItems(menu, page);
                if (!comicDouble) { menu.IsOpen = true; return; }
                menu.Items.Add(new Separator());
            }
            AddPairItems(menu, page);
            menu.IsOpen = true;
        }
        void AddPairItems(ContextMenu menu, int page)
        {
            int previous = menu.Items.Count;
            for (int offset = -1; offset <= 1; offset += 2)
            {
                int neighbor = page + offset;
                int first = Math.Min(page, neighbor);
                if (!ComicLayout.CanPair(comic, first)) continue;
                var pair = new MenuItem { Header = "第 " + (page + 1) + " 页与第 " + (neighbor + 1) + " 页组成双页" };
                pair.Click += delegate { PreviewPair(first); };
                menu.Items.Add(pair);
            }
            if (menu.Items.Count == previous)
                menu.Items.Add(new MenuItem { Header = "此页单独显示", IsEnabled = false });
            int editIndex = comicPairs.FindLastIndex(p => p.First <= page && (p.FromHere || page <= p.First + 1));
            if (editIndex >= 0)
            {
                menu.Items.Add(new Separator());
                var original = new MenuItem { Header = "恢复这一项配对调整" };
                original.Click += delegate { comicPairs.RemoveAt(editIndex); RebuildComic(); SaveComic(); };
                menu.Items.Add(original);
            }
            if (comicPairs.Count > 0)
            {
                var all = new MenuItem { Header = "恢复全书原始配对" };
                all.Click += delegate { comicPairs.Clear(); RebuildComic(); SaveComic(); };
                menu.Items.Add(all);
            }
        }
        void PreviewPair(int first)
        {
            var existing = comicPairs.FindLast(p => p.First == first);
            var dialog = new Window
            {
                Title = "预览第 " + (first + 1) + "–" + (first + 2) + " 页",
                Owner = Window, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
                Width = Math.Min(760, Window.ActualWidth), Height = Math.Min(650, Window.ActualHeight),
                MinWidth = 540, MinHeight = 410, Background = new SolidColorBrush(Color.FromRgb(246, 247, 241)),
                FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 14
            };
            var panel = new DockPanel { Margin = new Thickness(15) };
            dialog.Content = panel;
            var footer = new StackPanel { Margin = new Thickness(0,10,0,0) };
            DockPanel.SetDock(footer, Dock.Bottom);
            panel.Children.Add(footer);
            var labels = new TextBlock { Margin = new Thickness(2, 0, 0, 8) };
            footer.Children.Add(labels);
            var original = new CheckBox { Content = "切换开本时保留这组画面的原书左右位置",
                IsChecked = existing != null && existing.OriginalSides, Margin = new Thickness(2,0,0,11) };
            footer.Children.Add(original);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            footer.Children.Add(actions);
            var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(12,5,12,5) };
            var local = new Button { Content = "仅调整这一组", IsDefault = existing == null || !existing.FromHere,
                Padding = new Thickness(12,5,12,5), Margin = new Thickness(9,0,0,0) };
            var follow = new Button { Content = "从这里开始重新配对", IsDefault = existing != null && existing.FromHere,
                Padding = new Thickness(12,5,12,5), Margin = new Thickness(9,0,0,0) };
            actions.Children.Add(cancel); actions.Children.Add(local); actions.Children.Add(follow);
            var preview = new PaperSurface { Paper = comicPaper.Paper };
            panel.Children.Add(preview);
            Action render = delegate {
                bool rtl = original.IsChecked == true ? comic.RightToLeft : comicLayout.RightToLeft;
                if (preview.ActualWidth < 30 || preview.ActualHeight < 30) return;
                var pair = ComicLayout.Pair(first, false);
                preview.Page = DrawSpread(pair, new Rect(7, 7, preview.ActualWidth - 14, preview.ActualHeight - 14), rtl);
                preview.InvalidateVisual();
                labels.Text = "左页 " + (pair.Left(rtl) + 1) + "　　右页 " + (pair.Right(rtl) + 1);
            };
            preview.SizeChanged += delegate { render(); };
            original.Checked += delegate { render(); };
            original.Unchecked += delegate { render(); };
            bool fromHere = false;
            local.Click += delegate { dialog.DialogResult = true; };
            follow.Click += delegate { fromHere = true; dialog.DialogResult = true; };
            if (dialog.ShowDialog() != true) return;
            ApplyComicPair(first, fromHere, original.IsChecked == true);
        }
        void ApplyComicPair(int first, bool fromHere, bool originalSides)
        {
            comicPairs.RemoveAll(p => p.First == first);
            comicPairs.Add(new ComicPair { First = first, FromHere = fromHere, OriginalSides = originalSides });
            RebuildComic();
            SaveComic();
        }
    }
}
