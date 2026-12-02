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
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Shujian
{
    public sealed class ComicThumbnail : INotifyPropertyChanged
    {
        public string Title { get; set; }
        public BitmapSource Preview { get; private set; }
        public int Angle { get; private set; }
        public event PropertyChangedEventHandler PropertyChanged;
        public void Show(BitmapSource source)
        {
            Preview = source;
            Notify("Preview");
        }
        public void Rotate(int angle)
        {
            Angle = angle;
            Notify("Angle");
        }
        void Notify(string property)
        {
            var changed = PropertyChanged;
            if (changed != null) changed(this, new PropertyChangedEventArgs(property));
        }
    }

    public sealed partial class ReaderWindow
    {
        readonly PaperSurface comicPaper = new PaperSurface { Paper = Color.FromRgb(52, 60, 55) };
        readonly List<ComicPair> comicPairs = new List<ComicPair>();
        readonly Dictionary<int, Task<BitmapSource>> comicImages = new Dictionary<int, Task<BitmapSource>>();
        readonly HashSet<int> thumbRequests = new HashSet<int>();
        static readonly SemaphoreSlim ThumbnailWorkers = new SemaphoreSlim(2);
        Comic comic;
        ComicLayout comicLayout;
        ComicThumbnail[] thumbnails;
        CancellationTokenSource comicLifetime = new CancellationTokenSource();
        DispatcherTimer thumbTimer, comicResize;
        string comicSample;
        bool comicDouble, comicSync, comicSidebar = true;
        int comicPage, comicDirection;

        void SetupComic()
        {
            Get<Grid>("ComicPaperHost").Children.Add(comicPaper);
            comicPaper.Preview = PreviewComicTurn;
            comicPaper.Commit = CommitComicTurn;
            comicPaper.SelectPage = point => SelectComicAt(point);
            comicPaper.TurnLeaf = sign => {
                var current = comicLayout.Spreads[comicLayout.SpreadAt(comicPage)];
                var adjacent = comicLayout.Spreads[comicLayout.SpreadAt(comicPage) + LogicalDirection(sign)];
                return IsOpenSpread(current) && IsOpenSpread(adjacent);
            };
            comicResize = Timer(70, DrawComic);
            thumbTimer = Timer(55, LoadVisibleThumbnails);
            comicPaper.SizeChanged += delegate {
                if (comic == null) return;
                comicPaper.Reset(); ResetComicView(); Restart(comicResize);
            };
            SetupComicView();
            var mode = Get<ComboBox>("ComicMode");
            mode.ItemsSource = new[] { "单页", "双页" };
            mode.SelectionChanged += delegate {
                if (comic == null || comicSync || mode.SelectedIndex < 0) return;
                comicDouble = mode.SelectedIndex == 1; RebuildComic();
            };
            var direction = Get<ComboBox>("ComicDirection");
            direction.ItemsSource = new[] { "跟随原书", "从左往右读 · 左开本", "从右往左读 · 右开本" };
            direction.SelectionChanged += delegate {
                if (comic == null || comicSync || direction.SelectedIndex < 0) return;
                comicDirection = direction.SelectedIndex; RebuildComic();
            };
            Button("ComicSampleButton", delegate { OpenFile(comicSample, null); });
            Button("ComicLeft", delegate { TurnComic(-1); });
            Button("ComicRight", delegate { TurnComic(1); });
            Button("ComicPairButton", delegate { OpenPairMenu(Get<Button>("ComicPairButton"), PlacementMode.Top); });
            Button("ComicTocTab", delegate { ComicSidebarTab(false); });
            Button("ComicThumbTab", delegate { ComicSidebarTab(true); });
            Button("ComicSidebar", delegate {
                comicSidebar = !comicSidebar;
                Get<ColumnDefinition>("ComicSideWidth").Width = new GridLength(comicSidebar ? 204 : 0);
                Get<Border>("ComicSide").Visibility = comicSidebar ? Visibility.Visible : Visibility.Collapsed;
                Get<Button>("ComicSidebar").Content = comicSidebar ? "收起侧栏" : "目录 / 缩略图";
            });
            Button("CloseComicSettings", HideSettings);
            Get<CheckBox>("ComicAnimated").Click += delegate {
                comicPaper.Reset();
                comicPaper.Animated = Get<CheckBox>("ComicAnimated").IsChecked == true;
                paper.Animated = comicPaper.Animated;
                Get<CheckBox>("AnimateCheck").IsChecked = paper.Animated;
                db.Set("animation", paper.Animated ? "1" : "0");
            };
            var input = Get<TextBox>("ComicPageInput");
            input.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key != Key.Enter || comic == null) return;
                int page;
                if (Int32.TryParse(input.Text, out page) && page >= 1 && page <= comic.Pages.Count)
                { comicPaper.Focus(); SetComicPage(page - 1); }
                else
                { Get<TextBlock>("ComicStatus").Text = "请输入 1 至 " + comic.Pages.Count + " 的页码"; input.SelectAll(); }
                e.Handled = true;
            };
            var toc = Get<ListBox>("ComicToc");
            toc.SelectionChanged += delegate {
                var link = toc.SelectedItem as ComicLink;
                if (comic != null && !comicSync && link != null) SetComicPage(link.Index);
            };
            var thumbs = Get<ListBox>("ComicThumbs");
            thumbs.SelectionChanged += delegate {
                if (comic != null && !comicSync && thumbs.SelectedIndex >= 0) SetComicPage(thumbs.SelectedIndex);
            };
            thumbs.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(delegate { Restart(thumbTimer); }));
            thumbs.IsVisibleChanged += delegate { if (thumbs.IsVisible) Restart(thumbTimer); };
            Window.Closed += delegate { CloseComic(); };
        }

        async void OpenComic(string path)
        {
            var token = Renew(ref opening);
            long initialFolder = NewBookFolder();
            try
            {
                Save();
                path = Path.GetFullPath(path);
                var previous = db.Books().FirstOrDefault(entry => String.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase));
                Get<TextBlock>("BookTitle").Text = "正在打开 " + Path.GetFileNameWithoutExtension(path) + "…";
                var loaded = await Task.Run(() => Comic.Read(path, token), token);
                if (token.IsCancellationRequested || closing) return;
                Save(); CloseComic(); HideSettings();
                reflow.Cancel(); searching.Cancel(); queryTimer.Stop(); resize.Stop(); save.Stop(); paper.Reset();
                book = null; layout = null; paper.Page = null; navVersion++;
                comic = loaded;
                comicPage = 0;
                comicDouble = Window.ActualWidth >= Window.ActualHeight;
                comicDirection = 0;
                if (previous != null) RestoreComic(previous);
                comicSync = true;
                Get<ComboBox>("ComicMode").SelectedIndex = comicDouble ? 1 : 0;
                Get<ComboBox>("ComicDirection").SelectedIndex = comicDirection;
                thumbnails = comic.Pages.Select((page, index) => {
                    var thumb = new ComicThumbnail { Title = "第 " + (index + 1) + " 页" };
                    thumb.Rotate(ComicAngle(index));
                    return thumb;
                }).ToArray();
                Get<ListBox>("ComicToc").ItemsSource = comic.Contents;
                Get<ListBox>("ComicThumbs").ItemsSource = thumbnails;
                comicSync = false;
                Get<Button>("ComicTocTab").IsEnabled = comic.Contents.Count > 0;
                comicPaper.Animated = paper.Animated; Get<CheckBox>("ComicAnimated").IsChecked = comicPaper.Animated;
                Get<Grid>("Reader").Visibility = Visibility.Collapsed;
                Get<Grid>("Shelf").Visibility = Visibility.Collapsed;
                Get<Grid>("ComicReader").Visibility = Visibility.Visible;
                Get<Button>("SettingsButton").IsEnabled = true;
                RestoreBookTitle();
                ComicSidebarTab(comic.Contents.Count == 0);
                Window.UpdateLayout();
                RebuildComic(); SaveComic(previous == null ? (long?)initialFolder : null); comicPaper.Focus();
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (!token.IsCancellationRequested) { RestoreBookTitle(); Error("打开漫画失败：" + e.Message); }
            }
        }
        void RestoreBookTitle()
        {
            string title = comic != null ? comic.Title : book != null ? Path.GetFileNameWithoutExtension(book.Path) : null;
            Get<TextBlock>("BookTitle").Text = title ?? "本地书架";
            Window.Title = title == null ? "书间 · 本地阅读器" : title + " · 书间";
        }
        void CloseComic()
        {
            comic = null; comicLayout = null; thumbnails = null;
            comicLifetime.Cancel(); comicLifetime = new CancellationTokenSource();
            comicImages.Clear(); comicPairs.Clear(); thumbRequests.Clear();
            comicRotations.Clear(); comicArtwork = null; ResetComicView();
            comicResize.Stop(); thumbTimer.Stop(); comicPaper.Reset(); comicPaper.Page = null; comicPaper.BookBounds = Rect.Empty;
            Get<Grid>("ComicReader").Visibility = Visibility.Collapsed;
            Get<ListBox>("ComicThumbs").ItemsSource = null; Get<ListBox>("ComicToc").ItemsSource = null;
        }
        void SaveComic(long? initialFolder = null)
        {
            var data = new List<string> { "comic", comic.Pages[comicPage].Id, comicDouble ? "2" : "1", comicDirection.ToString() };
            foreach (var pair in comicPairs)
            {
                data.Add(String.Join("\t", comic.Pages[pair.First].Id, comic.Pages[pair.First + 1].Id,
                    pair.FromHere ? "tail" : "one", pair.OriginalSides ? "lock" : ""));
            }
            foreach (var rotation in comicRotations)
                data.Add(String.Join("\t", "rotate", comic.Pages[rotation.Key].Id, rotation.Value.ToString()));
            PersistProgress(new BookEntry { Path = comic.Path, Position = comicPage, Quote = String.Join("\n", data),
                Chapter = "漫画 · 第 " + (comicPage + 1) + " 页", Encoding = 0 }, initialFolder);
        }
        void RestoreComic(BookEntry previous)
        {
            comicPage = (int)Math.Max(0, Math.Min(comic.Pages.Count - 1L, previous.Position));
            var data = (previous.Quote ?? "").Split('\n');
            if (data.Length < 4 || data[0] != "comic") return;
            int savedPage = comic.Pages.FindIndex(p => p.Id == data[1]);
            if (savedPage >= 0) comicPage = savedPage;
            comicDouble = data[2] == "2";
            int direction;
            if (Int32.TryParse(data[3], out direction) && direction >= 0 && direction <= 2) comicDirection = direction;
            foreach (var line in data.Skip(4))
            {
                var fields = line.Split('\t');
                if (fields.Length == 3 && fields[0] == "rotate")
                {
                    int page = comic.Pages.FindIndex(p => p.Id == fields[1]);
                    int turns;
                    if (page >= 0 && Int32.TryParse(fields[2], out turns) && turns >= 1 && turns <= 3)
                        comicRotations[page] = turns;
                    continue;
                }
                if (fields.Length != 4) continue;
                int first = comic.Pages.FindIndex(p => p.Id == fields[0]);
                if (ComicLayout.CanPair(comic, first) && comic.Pages[first + 1].Id == fields[1])
                    comicPairs.Add(new ComicPair { First = first, FromHere = fields[2] == "tail", OriginalSides = fields[3] == "lock" });
            }
        }
        void ComicKey(KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { HideSettings(); comicPaper.Focus(); }
            else if (Keyboard.Modifiers != ModifierKeys.None || Keyboard.FocusedElement is TextBox ||
                Keyboard.FocusedElement is ComboBox || Get<Border>("ComicOptions").IsVisible) return;
            else if (e.Key == Key.Left) TurnComic(-1);
            else if (e.Key == Key.Right) TurnComic(1);
            else if (e.Key == Key.PageDown) TurnComic(PhysicalDirection(1));
            else if (e.Key == Key.PageUp) TurnComic(PhysicalDirection(-1));
            else if (e.Key == Key.D0 || e.Key == Key.NumPad0) FitComic();
            else return;
            e.Handled = true;
        }
        int PhysicalDirection(int logical) { return comicLayout.RightToLeft ? -logical : logical; }
        int LogicalDirection(int physical) { return PhysicalDirection(physical); }
        static bool IsOpenSpread(ComicSpread group)
        {
            return group.First != group.Last || group.Side == PageSide.Left || group.Side == PageSide.Right;
        }
        void RebuildComic()
        {
            bool rightToLeft = comicDirection == 0 ? comic.RightToLeft : comicDirection == 2;
            comicLayout = new ComicLayout(comic, comicDouble, rightToLeft, comicPairs);
            SetComicPage(comicPage);
        }
        void SetComicPage(int index)
        {
            comicPage = index;
            comicPaper.Reset();
            ResetComicView();
            DrawComic();
            UpdateComicStatus();
            Restart(save);
        }
        void SelectComicAt(Point point)
        {
            Matrix inverse = comicView;
            inverse.Invert();
            point = inverse.Transform(point);
            if (comicLayout == null || !comicPaper.BookBounds.Contains(point)) return;
            var group = comicLayout.Spreads[comicLayout.SpreadAt(comicPage)];
            if (!IsOpenSpread(group)) return;
            Rect sheet = comicPaper.BookBounds;
            bool rtl = comicLayout.RightToLeftFor(group);
            int index = point.X < sheet.Left + sheet.Width / 2 ? group.Left(rtl) : group.Right(rtl);
            if (index >= 0 && index != comicPage) { comicPage = index; UpdateComicStatus(); Restart(save); }
        }
        void UpdateComicStatus()
        {
            int view = comicLayout.SpreadAt(comicPage);
            var group = comicLayout.Spreads[view];
            string range = group.First == group.Last ? "第 " + (group.First + 1) + " 页" :
                "第 " + (group.First + 1) + "–" + (group.Last + 1) + " 页 · 当前 " + (comicPage + 1);
            string reading = comicLayout.RightToLeft ? "右开本" : "左开本";
            Get<TextBlock>("ComicStatus").Text = range + " · " + reading;
            Get<TextBox>("ComicPageInput").Text = (comicPage + 1).ToString();
            Get<TextBlock>("ComicTotal").Text = "/ " + comic.Pages.Count;
            var section = comic.Contents.Where(x => x.Index <= comicPage).OrderBy(x => x.Index).LastOrDefault();
            Get<TextBlock>("ComicChapter").Text = section == null ? "" : section.Title;
            var left = Get<Button>("ComicLeft");
            var right = Get<Button>("ComicRight");
            left.IsEnabled = InRange(view + LogicalDirection(-1));
            right.IsEnabled = InRange(view + LogicalDirection(1));
            left.ToolTip = LogicalDirection(-1) > 0 ? "下一页或下一组（←）" : "上一页或上一组（←）";
            right.ToolTip = LogicalDirection(1) > 0 ? "下一页或下一组（→）" : "上一页或上一组（→）";
            Get<Button>("ComicPairButton").IsEnabled = comicDouble;
            comicSync = true;
            var thumbs = Get<ListBox>("ComicThumbs");
            thumbs.SelectedIndex = comicPage;
            if (thumbs.IsVisible) thumbs.ScrollIntoView(thumbnails[comicPage]);
            Get<ListBox>("ComicToc").SelectedItem = section;
            comicSync = false;
        }
        bool InRange(int view) { return view >= 0 && view < comicLayout.Spreads.Count; }
        DrawingGroup PreviewComicTurn(int sign)
        {
            int view = comicLayout.SpreadAt(comicPage) + LogicalDirection(sign);
            return InRange(view) ? DrawSpread(comicLayout.Spreads[view], comicPaper.BookBounds, null) : null;
        }
        void CommitComicTurn(int sign)
        {
            int view = comicLayout.SpreadAt(comicPage) + LogicalDirection(sign);
            if (InRange(view)) SetComicPage(comicLayout.Spreads[view].First);
        }
        void DrawComic()
        {
            if (comicLayout == null || comicPaper.ActualWidth < 20 || comicPaper.ActualHeight < 20) return;
            double height = comicPaper.ActualHeight - 16;
            double width = Math.Min(comicPaper.ActualWidth - 14, height * 1.65);
            var bounds = new Rect((comicPaper.ActualWidth - width) / 2, 8, width, height);
            comicPaper.BookBounds = bounds;
            int view = comicLayout.SpreadAt(comicPage);
            comicArtwork = DrawSpread(comicLayout.Spreads[view], bounds, null);
            RenderComicView();
            WarmComicImages(view);
        }
        void WarmComicImages(int view)
        {
            int lower = comicLayout.Spreads[Math.Max(0, view - 1)].First;
            int upper = comicLayout.Spreads[Math.Min(comicLayout.Spreads.Count - 1, view + 1)].Last;
            foreach (int page in comicImages.Keys.Where(p => p < lower || p > upper).ToArray()) comicImages.Remove(page);
            for (int p = lower; p <= upper; p++) ComicImage(p);
        }
        Task<BitmapSource> ComicImage(int page)
        {
            Task<BitmapSource> task;
            if (comicImages.TryGetValue(page, out task)) return task;
            var source = comic; var token = comicLifetime.Token;
            task = Task.Run(() => token.IsCancellationRequested ? null : ReadComicImage(source, page, 0));
            comicImages[page] = task;
            return task;
        }
        static BitmapSource ReadComicImage(Comic source, int page, int width)
        {
            try { return source.Image(page, width); }
            catch (IOException) { return null; }
            catch (InvalidDataException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (FormatException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (System.Runtime.InteropServices.COMException) { return null; }
        }
        DrawingGroup DrawSpread(ComicSpread spread, Rect bounds, bool? rtl)
        {
            var result = new DrawingGroup();
            if (bounds.IsEmpty) return result;
            using (var draw = result.Open())
            {
                if (!IsOpenSpread(spread)) DrawComicImage(draw, spread.First, bounds, PageSide.Center, Double.PositiveInfinity);
                else
                {
                    bool direction = rtl ?? comicLayout.RightToLeftFor(spread);
                    int left = spread.Left(direction), right = spread.Right(direction);
                    double half = bounds.Width / 2;
                    var leftBox = new Rect(bounds.Left, bounds.Top, half, bounds.Height);
                    var rightBox = new Rect(bounds.Left + half, bounds.Top, half, bounds.Height);
                    double fitHeight = bounds.Height;
                    bool equalOrientation = left < 0 || right < 0 || ComicAngle(left) % 180 == ComicAngle(right) % 180;
                    if (equalOrientation)
                    {
                        foreach (int index in new[] { left, right })
                        {
                            if (index < 0) continue;
                            var image = ComicImage(index).GetAwaiter().GetResult();
                            if (image == null) continue;
                            Size size = OrientedSize(image, ComicAngle(index));
                            fitHeight = Math.Min(fitHeight, half * size.Height / size.Width);
                        }
                    }
                    if (left >= 0) DrawComicImage(draw, left, leftBox, PageSide.Left, fitHeight);
                    if (right >= 0) DrawComicImage(draw, right, rightBox, PageSide.Right, fitHeight);
                }
            }
            result.Freeze();
            return result;
        }
        void DrawComicImage(DrawingContext drawing, int index, Rect cell, PageSide side, double fitHeight)
        {
            var image = ComicImage(index).GetAwaiter().GetResult();
            if (image == null)
            {
                var missing = new FormattedText("无法读取第 " + (index + 1) + " 页", System.Globalization.CultureInfo.GetCultureInfo("zh-CN"),
                    FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 15, Brushes.White, VisualTreeHelper.GetDpi(comicPaper).PixelsPerDip);
                drawing.DrawText(missing, new Point(cell.X + Math.Max(5, (cell.Width - missing.Width) / 2), cell.Y + cell.Height / 2));
                return;
            }
            int angle = ComicAngle(index);
            Size size = OrientedSize(image, angle);
            double scale = Math.Min(cell.Width / size.Width, Math.Min(cell.Height, fitHeight) / size.Height);
            double width = size.Width * scale, height = size.Height * scale;
            double x = side == PageSide.Left ? cell.Right - width : side == PageSide.Right ? cell.Left : cell.X + (cell.Width - width) / 2;
            double y = cell.Y + (cell.Height - height) / 2;
            if (angle == 0)
            {
                drawing.DrawImage(image, new Rect(x, y, width, height));
                return;
            }
            double centerX = x + width / 2, centerY = y + height / 2;
            double sourceWidth = image.PixelWidth * scale, sourceHeight = image.PixelHeight * scale;
            drawing.PushTransform(new RotateTransform(angle, centerX, centerY));
            drawing.DrawImage(image, new Rect(centerX - sourceWidth / 2, centerY - sourceHeight / 2, sourceWidth, sourceHeight));
            drawing.Pop();
        }
        void ComicSidebarTab(bool showThumbnails)
        {
            Get<ListBox>("ComicToc").Visibility = showThumbnails ? Visibility.Collapsed : Visibility.Visible;
            var thumbs = Get<ListBox>("ComicThumbs");
            thumbs.Visibility = showThumbnails ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("ComicTocTab").FontWeight = showThumbnails ? FontWeights.Normal : FontWeights.Bold;
            Get<Button>("ComicThumbTab").FontWeight = showThumbnails ? FontWeights.Bold : FontWeights.Normal;
            if (showThumbnails && thumbnails != null) { thumbs.ScrollIntoView(thumbnails[comicPage]); Restart(thumbTimer); }
        }
        void LoadVisibleThumbnails()
        {
            var list = Get<ListBox>("ComicThumbs");
            if (comic == null || list.Visibility != Visibility.Visible || !comicSidebar) return;
            var scroll = VisualChild<ScrollViewer>(list);
            int start = scroll == null ? comicPage : Math.Max(0, (int)scroll.VerticalOffset);
            int end = Math.Min(thumbnails.Length, start + Math.Max(4, (int)Math.Ceiling(list.ActualHeight / 95) + 2));
            for (int i = start; i < end; i++)
                if (thumbnails[i].Preview == null && thumbRequests.Add(i)) LoadThumbnail(i);
        }
        async void LoadThumbnail(int index)
        {
            var token = comicLifetime.Token; var source = comic;
            try
            {
                await ThumbnailWorkers.WaitAsync(token);
                BitmapSource image;
                try { image = await Task.Run(() => ReadComicImage(source, index, 100), token); }
                finally { ThumbnailWorkers.Release(); }
                if (!token.IsCancellationRequested) thumbnails[index].Show(image);
            }
            catch (OperationCanceledException) { }
        }
    }
}
