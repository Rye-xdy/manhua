using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Shujian
{
    public sealed class NavItem : INotifyPropertyChanged
    {
        public string Title { get; set; }
        public int Index = -1;
        public NavItem Parent;
        public List<NavItem> Children { get; set; }
        bool expanded, selected;
        string page;
        public bool Expanded { get { return expanded; } set { if (expanded != value) { expanded = value; Changed("Expanded"); } } }
        public bool Selected { get { return selected; } set { if (selected != value) { selected = value; Changed("Selected"); } } }
        public string PageLabel { get { return page; } set { if (page != value) { page = value; Changed("PageLabel"); } } }
        public event PropertyChangedEventHandler PropertyChanged;
        void Changed(string name) { var handler = PropertyChanged; if (handler != null) handler(this, new PropertyChangedEventArgs(name)); }
    }
    public sealed class SearchHit
    {
        public string Title { get; set; }
        public string Snippet { get; set; }
        public int Index;
    }
    public sealed partial class ReaderWindow
    {
        List<NavItem> navItems = new List<NavItem>();
        NavItem selectedNode;
        bool updatingTree, updatingHits;
        List<int> matches = new List<int>();
        int searchOrigin = -1, selectedHit = -1, groupStart;
        string queryText = "";
        const int GroupSize = 80;

        void BuildContents()
        {
            updatingTree = true;
            try
            {
                var roots = new List<NavItem>();
                var groups = new Dictionary<string, NavItem>();
                navItems.Clear(); selectedNode = null;
                for (int i = 0; i < book.Chapters.Count; i++)
                {
                    var c = book.Chapters[i];
                    NavItem parent;
                    if (!groups.TryGetValue(c.VolumeKey, out parent))
                    {
                        parent = new NavItem { Title = c.Volume, Children = new List<NavItem>() };
                        groups.Add(c.VolumeKey, parent); roots.Add(parent);
                    }
                    else if (parent.Title == c.VolumeKey && c.Volume.Length > parent.Title.Length) parent.Title = c.Volume;
                    var node = new NavItem { Title = c.Title, Index = i, Parent = parent };
                    parent.Children.Add(node); navItems.Add(node);
                }
                Get<TreeView>("Contents").ItemsSource = roots;
                SelectNode(chapter);
            }
            finally { updatingTree = false; }
        }
        void SelectNode(int id)
        {
            if (id >= navItems.Count) return;
            var node = navItems[id]; if (selectedNode == node && node.Selected) return;
            bool old = updatingTree; updatingTree = true;
            if (selectedNode != null) selectedNode.Selected = false;
            selectedNode = node; node.Parent.Expanded = true; node.Selected = true;
            updatingTree = old;
            RevealSelected();
        }
        void RevealSelected()
        {
            var node = selectedNode;
            if (node == null || searchMode || !sideVisible) return;
            Window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate {
                if (node != selectedNode || !IsReader || searchMode || !sideVisible || closing) return;
                updatingTree = true;
                try
                {
                    var root = Realize(Get<TreeView>("Contents"), node.Parent);
                    if (root == null) return;
                    root.IsExpanded = true;
                    var row = Realize(root, node);
                    if (row != null) { row.IsSelected = true; row.BringIntoView(); }
                }
                finally { updatingTree = false; }
            }));
        }
        static TreeViewItem Realize(ItemsControl owner, NavItem item)
        {
            var row = owner.ItemContainerGenerator.ContainerFromItem(item) as TreeViewItem;
            if (row != null) return row;
            owner.ApplyTemplate(); owner.UpdateLayout();
            var presenter = VisualChild<ItemsPresenter>(owner);
            if (presenter == null) return null;
            presenter.ApplyTemplate();
            var panel = VisualChild<VirtualizingPanel>(presenter);
            int index = owner.Items.IndexOf(item);
            if (panel != null && index >= 0) { panel.BringIndexIntoViewPublic(index); owner.UpdateLayout(); }
            return owner.ItemContainerGenerator.ContainerFromItem(item) as TreeViewItem;
        }
        static T VisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                var found = child as T ?? VisualChild<T>(child);
                if (found != null) return found;
            }
            return null;
        }
        void SelectChapter(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            var node = e.NewValue as NavItem;
            if (updatingTree || node == null || node.Index < 0 || layout == null) return;
            hit = -1; Navigate(book.StartOf(node.Index));
        }
        async void Rebuild(int target)
        {
            if (book == null || !IsReader || closing) return;
            int width = (int)paper.ActualWidth, height = (int)paper.ActualHeight;
            if (width < 120 || height < 90) return;
            if (layout != null && layout.Width == width && layout.Height == height && layout.Size == fontSize) return;
            var token = Renew(ref reflow);
            var pg = new Pagination(book, width, height, fontSize);
            layout = pg; paper.Reset(); paper.Page = null; paper.InvalidateVisual();
            foreach (var row in navItems) row.PageLabel = "";
            Navigate(target);
            int priority = chapter;
            try
            {
                await Task.Run(delegate {
                    token.ThrowIfCancellationRequested();
                    bool cached = pg.Load(db.LoadCache("pages", pg.Book.Path, pg.Stamp));
                    if (!cached)
                    {
                        for (int i = Math.Max(0, priority - 1); i < Math.Min(pg.Pages.Length, priority + 2); i++) pg.ChapterPages(i, token);
                    }
                    pg.Finish(token); token.ThrowIfCancellationRequested();
                    if (!cached) db.Cache("pages", pg.Book.Path, pg.Stamp, pg.ToBytes());
                }, token);
                if (token.IsCancellationRequested || layout != pg) return;
                for (int i = 0; i < navItems.Count; i++) navItems[i].PageLabel = (pg.Prefix[i] + 1).ToString();
                UpdateStatus();
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { if (!token.IsCancellationRequested) Error("计算全书页码失败：" + e.Message); }
        }
        async void Navigate(int target)
        {
            if (layout == null || closing) return;
            var pg = layout; int version = ++navVersion;
            var token = reflow.Token;
            target = Math.Max(0, Math.Min(target, book.Text.Length - 1));
            int dest = book.ChapterAt(target);
            int start = book.StartOf(dest);
            try
            {
                paper.Reset();
                if (target > start)
                {
                    var pages = pg.Pages[dest];
                    if (pages == null)
                    {
                        Get<TextBlock>("Status").Text = "正在定位文字…";
                        pages = await Task.Run(() => pg.ChapterPages(dest, token), token);
                    }
                    if (version != navVersion || token.IsCancellationRequested || closing) return;
                    start = pages[Novel.Floor(pages.Length, i => pages[i], target)];
                }
                chapter = dest; anchor = target;
                Paint(start); SelectNode(dest); Restart(save);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { if (!token.IsCancellationRequested) Error("定位书页失败：" + e.Message); }
        }
        void Paint(int start)
        {
            paper.Page = layout.Draw(chapter, start, ink, hit, hitLength, out pageNext);
            pageStart = start; paper.InvalidateVisual(); UpdateStatus();
        }
        void UpdateStatus()
        {
            if (layout == null) return;
            var starts = layout.Pages[chapter];
            int local = starts == null ? 0 : Novel.Floor(starts.Length, i => starts[i], pageStart);
            var prefix = Volatile.Read(ref layout.Prefix);
            var pageInput = Get<TextBox>("PageInput");
            Get<TextBlock>("ChapterTitle").Text = book.Chapters[chapter].Title;
            Get<TextBlock>("Status").Text = prefix == null ? "正在计算全书页码…" : "本章 " + (local + 1) + " / " + starts.Length + " 页";
            pageInput.IsEnabled = prefix != null;
            if (!pageInput.IsKeyboardFocused) pageInput.Text = prefix == null ? "…" : (prefix[chapter] + local + 1).ToString();
            Get<TextBlock>("TotalPages").Text = prefix == null ? "/ …" : "/ " + prefix[prefix.Length - 1];
            Get<Button>("PrevPage").IsEnabled = chapter != 0 || pageStart != book.StartOf(0);
            Get<Button>("NextPage").IsEnabled = pageNext >= 0 || chapter + 1 < book.Chapters.Count;
        }
        void JumpPage()
        {
            if (layout == null || layout.Prefix == null) return;
            var prefix = layout.Prefix;
            int value;
            if (!int.TryParse(Get<TextBox>("PageInput").Text, out value) || value < 1 || value > prefix[prefix.Length - 1])
            {
                Get<TextBlock>("Status").Text = "请输入 1 至 " + prefix[prefix.Length - 1] + " 的页码"; Get<TextBox>("PageInput").SelectAll(); return;
            }
            int ch = Novel.Floor(book.Chapters.Count, i => prefix[i], value - 1);
            paper.Focus(); Navigate(layout.Pages[ch][value - 1 - prefix[ch]]);
        }
        bool Neighbor(int sign, out int ch, out int start)
        {
            ch = chapter; start = -1;
            if (sign > 0)
            {
                if (pageNext >= 0) start = pageNext;
                else if (chapter + 1 < book.Chapters.Count) start = book.StartOf(++ch);
            }
            else
            {
                if (pageStart == book.StartOf(chapter)) { if (chapter == 0) return false; ch--; }
                var pages = layout.Pages[ch];
                if (pages == null) return false;
                int prev = Novel.Floor(pages.Length, i => pages[i], pageStart - 1);
                start = pages[prev];
            }
            return start >= 0;
        }
        async void PreparePrevious(int ch)
        {
            var pg = layout; var token = reflow.Token; int v = navVersion;
            try
            {
                await Task.Run(() => pg.ChapterPages(ch, token), token);
                if (!token.IsCancellationRequested && navVersion == v && IsReader && !closing) paper.Turn(-1);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { if (!token.IsCancellationRequested) Error(e.Message); }
        }
        DrawingGroup PreviewTurn(int sign)
        {
            if (layout == null) return null;
            int ch, start, next;
            if (!Neighbor(sign, out ch, out start))
            {
                if (sign < 0 && (chapter > 0 || pageStart > book.StartOf(0)) && layout.Pages[ch] == null) PreparePrevious(ch);
                return null;
            }
            return layout.Draw(ch, start, ink, hit, hitLength, out next);
        }
        void CommitTurn(int sign)
        {
            int ch, start;
            if (!Neighbor(sign, out ch, out start)) return;
            navVersion++; chapter = ch; anchor = start; Paint(start); SelectNode(ch); Restart(save);
        }

        async void RunSearch()
        {
            if (book == null || closing) return;
            string query = Get<TextBox>("SearchInput").Text.Trim();
            var token = Renew(ref searching); var source = book;
            try
            {
                selectedHit = -1; hit = -1; hitLength = 0; groupStart = 0; queryText = query;
                matches = new List<int>(); ListHits(0);
                if (layout != null && paper.Page != null) Paint(pageStart);
                if (query.Length == 0) return;
                Get<TextBlock>("SearchCount").Text = "正在搜索…";
                var found = await Task.Run(() => source.Find(query, token), token);
                if (token.IsCancellationRequested || source != book) return;
                matches = found; ListHits(0);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { if (!token.IsCancellationRequested) Error("搜索失败：" + e.Message); }
        }
        void ListHits(int from)
        {
            updatingHits = true;
            groupStart = from;
            var list = new List<SearchHit>();
            for (int i = from; i < Math.Min(from + GroupSize, matches.Count); i++)
            {
                int pos = matches[i], left = Math.Max(0, pos - 13), end = Math.Min(book.Text.Length, pos + Math.Min(80, queryText.Length) + 24);
                list.Add(new SearchHit { Index = i, Title = book.Chapters[book.ChapterAt(pos)].Title,
                    Snippet = book.Text.Substring(left, end - left).Replace('\n', ' ').Trim() });
            }
            Get<ListBox>("Results").ItemsSource = list;
            string count = queryText.Length == 0 ? "输入要查找的字词" : "找到 " + matches.Count + " 处";
            if (matches.Count > GroupSize) count += "　" + (from + 1) + "–" + (from + list.Count);
            Get<TextBlock>("SearchCount").Text = count;
            Get<Button>("PrevHit").IsEnabled = Get<Button>("NextHit").IsEnabled = matches.Count > 0;
            Get<Button>("EarlierHits").IsEnabled = from > 0;
            Get<Button>("LaterHits").IsEnabled = from + GroupSize < matches.Count;
            Get<UniformGrid>("HitGroups").Visibility = matches.Count > GroupSize ? Visibility.Visible : Visibility.Collapsed;
            updatingHits = false;
        }
        void SelectHit()
        {
            if (updatingHits) return;
            var item = Get<ListBox>("Results").SelectedItem as SearchHit;
            if (item == null || item.Index >= matches.Count) return;
            selectedHit = item.Index; hit = matches[selectedHit]; hitLength = queryText.Length;
            if (searchOrigin < 0) searchOrigin = anchor;
            Navigate(hit);
        }
        void MoveHit(int delta)
        {
            if (matches.Count == 0) return;
            int index = selectedHit < 0 ? (delta > 0 ? 0 : matches.Count - 1) : (selectedHit + delta + matches.Count) % matches.Count;
            if (index < groupStart || index >= groupStart + GroupSize) ListHits(index / GroupSize * GroupSize);
            var list = Get<ListBox>("Results");
            list.SelectedIndex = index - groupStart; list.ScrollIntoView(list.SelectedItem);
        }
        void ReturnFromSearch()
        {
            if (searchOrigin < 0) return;
            int back = searchOrigin; searchOrigin = -1; hit = -1; selectedHit = -1;
            Get<ListBox>("Results").SelectedIndex = -1;
            Tab(false); Navigate(back);
        }
    }
}
