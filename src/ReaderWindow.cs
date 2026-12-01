using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Shujian
{
    internal static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            try
            {
                var app = new Application();
                var db = new Store(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShujianReader"));
                var reader = new ReaderWindow(db);
                reader.Window.ContentRendered += delegate { reader.Start(args.FirstOrDefault()); };
                app.Run(reader.Window);
            }
            catch (Exception e) { MessageBox.Show(e.Message, "书间 · 启动失败", MessageBoxButton.OK, MessageBoxImage.Error); }
        }
    }

    public sealed partial class ReaderWindow
    {
        public readonly Window Window;
        readonly Store db;
        readonly PaperSurface paper = new PaperSurface();
        readonly DispatcherTimer resize, save, queryTimer;
        readonly int[] codes = { 0, 65001, 54936, 936, 950, 1200, 1201 };
        CancellationTokenSource opening = new CancellationTokenSource(), reflow = new CancellationTokenSource(), searching = new CancellationTokenSource();
        Novel book;
        Pagination layout;
        int anchor, chapter, pageStart, pageNext, chosenEncoding, fontSize, navVersion;
        int hit = -1, hitLength;
        bool started, closing, sideVisible = true, searchMode;
        Color paperColor;
        Brush ink;
        string samplePath;
        readonly string originalCaption = "选择本地 TXT 小说或 EPUB 漫画，也可以将文件拖到窗口中。";
        public ReaderWindow(Store store)
        {
            db = store;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Reader.xaml"))
                Window = (Window)XamlReader.Load(stream);
            Get<Grid>("PaperHost").Children.Add(paper);
            fontSize = SettingInt("size", 22, 14, 42);
            Window.Width = Math.Min(SystemParameters.WorkArea.Width, SettingInt("width", 1150, 780, 5000));
            Window.Height = Math.Min(SystemParameters.WorkArea.Height, SettingInt("height", 800, 550, 4000));
            if (db.Get("maximized", "0") == "1") Window.WindowState = WindowState.Maximized;
            Color color;
            try { color = (Color)ColorConverter.ConvertFromString(db.Get("paper", "#FBF8EF")); }
            catch (FormatException) { color = Color.FromRgb(251, 248, 239); }
            ApplyColor(color, false);
            Get<TextBlock>("SizeValue").Text = fontSize.ToString();
            paper.Animated = db.Get("animation", "1") == "1";
            Get<CheckBox>("AnimateCheck").IsChecked = paper.Animated;
            resize = Timer(160, delegate { if (book != null && IsReader) Rebuild(anchor); });
            save = Timer(250, Save);
            queryTimer = Timer(170, RunSearch);
            paper.SizeChanged += delegate { if (book != null && IsReader) Restart(resize); };
            paper.Preview = PreviewTurn; paper.Commit = CommitTurn;
            Button("OpenButton", PickFile); Button("FirstOpen", PickFile);
            Button("SampleButton", delegate { OpenFile(samplePath, null); });
            Button("ShelfButton", ShowShelf);
            Button("FullScreenButton", delegate { SetFullScreen(true); });
            Button("ExitFullScreenButton", delegate { SetFullScreen(false); });
            Button("ToggleSide", delegate { SetSide(!sideVisible); });
            Button("ContentsTab", delegate { Tab(false); }); Button("SearchTab", delegate { Tab(true); });
            Button("SettingsButton", ToggleSettings); Button("CloseSettings", HideSettings);
            Button("Larger", delegate { FontBy(2); }); Button("Smaller", delegate { FontBy(-2); });
            Button("WhitePaper", delegate { ApplyColor(Color.FromRgb(254, 254, 251), true); });
            Button("WarmPaper", delegate { ApplyColor(Color.FromRgb(247, 236, 211), true); });
            Button("DarkPaper", delegate { ApplyColor(Color.FromRgb(39, 48, 45), true); });
            Button("CustomPaper", PickColor);
            Button("NextPage", delegate { paper.Turn(1); }); Button("PrevPage", delegate { paper.Turn(-1); });
            Button("PrevHit", delegate { MoveHit(-1); }); Button("NextHit", delegate { MoveHit(1); });
            Button("ReturnHit", ReturnFromSearch);
            Button("EarlierHits", delegate { ListHits(Math.Max(0, groupStart - GroupSize)); });
            Button("LaterHits", delegate { if (groupStart + GroupSize < matches.Count) ListHits(groupStart + GroupSize); });
            var anim = Get<CheckBox>("AnimateCheck");
            anim.Click += delegate { paper.Animated = anim.IsChecked == true; db.Set("animation", paper.Animated ? "1" : "0"); };
            var enc = Get<ComboBox>("Encodings");
            enc.ItemsSource = new[] { "自动识别", "UTF-8", "GB18030（简体中文）", "GBK（简体中文）", "Big5（繁体中文）", "UTF-16 LE", "UTF-16 BE" };
            enc.SelectionChanged += delegate { PreviewEncoding(); };
            Button("ApplyEncoding", delegate {
                if (book != null && enc.SelectedIndex >= 0) { HideSettings(); OpenFile(book.Path, codes[enc.SelectedIndex]); }
            });
            Get<TextBox>("PageInput").KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Enter) { JumpPage(); e.Handled = true; }
            };
            var shelf = Get<ListBox>("ShelfList");
            shelf.MouseDoubleClick += delegate { OpenSelected(); };
            shelf.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { OpenSelected(); e.Handled = true; } };
            Get<TextBox>("SearchInput").TextChanged += delegate { searching.Cancel(); Restart(queryTimer); };
            Get<TreeView>("Contents").SelectedItemChanged += SelectChapter;
            Get<TreeView>("Contents").PreviewMouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e) {
                var container = ItemsControl.ContainerFromElement(null, e.OriginalSource as DependencyObject) as TreeViewItem;
                var node = container == null ? null : container.Header as NavItem;
                if (node != null && node.Index == chapter && layout != null && pageStart != book.StartOf(chapter))
                { hit = -1; Navigate(book.StartOf(chapter)); }
            };
            Get<ListBox>("Results").SelectionChanged += delegate { SelectHit(); };
            Window.PreviewKeyDown += KeyPressed;
            Window.DragOver += delegate(object sender, DragEventArgs e) { e.Effects = DropPath(e) == null ? DragDropEffects.None : DragDropEffects.Copy; e.Handled = true; };
            Window.Drop += delegate(object sender, DragEventArgs e) { string path = DropPath(e); if (path != null) OpenFile(path, null); e.Handled = true; };
            SetupComic();
            Window.Closing += delegate {
                closing = true; opening.Cancel(); searching.Cancel(); reflow.Cancel(); resize.Stop(); save.Stop(); queryTimer.Stop(); paper.Reset();
                Save();
                var bounds = SavedWindowBounds;
                if (!bounds.IsEmpty && bounds.Width > 0)
                {
                    db.Set("width", ((int)bounds.Width).ToString()); db.Set("height", ((int)bounds.Height).ToString());
                    db.Set("maximized", SavedWindowState == WindowState.Maximized ? "1" : "0");
                }
            };
        }
        T Get<T>(string id) where T : class { return (T)Window.FindName(id); }
        void Button(string id, Action action) { Get<Button>(id).Click += delegate { action(); }; }
        static DispatcherTimer Timer(int delay, Action action)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delay) };
            t.Tick += delegate { t.Stop(); action(); };
            return t;
        }
        static void Restart(DispatcherTimer timer) { timer.Stop(); timer.Start(); }
        static CancellationToken Renew(ref CancellationTokenSource source) { source.Cancel(); source = new CancellationTokenSource(); return source.Token; }
        int SettingInt(string name, int fallback, int min, int max)
        {
            int n; return int.TryParse(db.Get(name, ""), out n) ? Math.Max(min, Math.Min(n, max)) : fallback;
        }
        bool IsReader { get { return Get<Grid>("Reader").Visibility == Visibility.Visible; } }
        public void Start(string path)
        {
            if (started) return; started = true;
            samplePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ziliao", "凡人修仙传.txt");
            string samples = Path.GetDirectoryName(samplePath);
            comicSample = Directory.Exists(samples) ? Directory.EnumerateFiles(samples, "*.epub").FirstOrDefault() : null;
            ShowShelf();
            if (!String.IsNullOrWhiteSpace(path)) OpenFile(path, null);
            else
            {
                var recent = db.Books().FirstOrDefault();
                if (recent != null && File.Exists(recent.Path)) OpenFile(recent.Path, null);
            }
        }
        void ShowShelf()
        {
            SetFullScreen(false);
            opening.Cancel(); Save(); HideSettings(); paper.Reset();
            reflow.Cancel(); searching.Cancel(); resize.Stop(); save.Stop(); queryTimer.Stop();
            CloseComic(); book = null; layout = null;
            Get<Grid>("Reader").Visibility = Visibility.Collapsed; Get<Grid>("Shelf").Visibility = Visibility.Visible;
            var books = db.Books();
            Get<ListBox>("ShelfList").ItemsSource = books;
            Get<StackPanel>("EmptyShelf").Visibility = books.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("SampleButton").Visibility = File.Exists(samplePath) ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("ComicSampleButton").Visibility = File.Exists(comicSample) ? Visibility.Visible : Visibility.Collapsed;
            Get<TextBlock>("ShelfCaption").Text = books.Count > 0 ? books.Count + " 本书　·　双击继续阅读" : originalCaption;
            Get<TextBlock>("BookTitle").Text = "本地书架"; Get<Button>("SettingsButton").IsEnabled = false;
        }
        void OpenSelected() { var b = Get<ListBox>("ShelfList").SelectedItem as BookEntry; if (b != null) OpenFile(b.Path, null); }
        void PickFile()
        {
            var dlg = new OpenFileDialog { Filter = "支持的书籍 (*.txt;*.epub)|*.txt;*.epub|文本小说 (*.txt)|*.txt|EPUB 漫画 (*.epub)|*.epub", CheckFileExists = true };
            if (dlg.ShowDialog(Window) == true) OpenFile(dlg.FileName, null);
        }
        static string DropPath(DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return null;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            return files == null ? null : files.FirstOrDefault(x => IsType(x, ".txt") || IsType(x, ".epub"));
        }
        static bool IsType(string path, string extension) { return String.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase); }
        async void OpenFile(string path, int? forceEncoding)
        {
            if (String.IsNullOrEmpty(path)) return;
            if (IsType(path, ".epub")) { OpenComic(path); return; }
            if (!IsType(path, ".txt")) { Error("请选择 TXT 小说或 EPUB 漫画。"); return; }
            var token = Renew(ref opening);
            try
            {
                Save(); path = Path.GetFullPath(path);
                var old = db.Books().FirstOrDefault(b => String.Equals(b.Path, path, StringComparison.OrdinalIgnoreCase));
                int encoding = forceEncoding ?? (old == null ? 0 : old.Encoding);
                Get<TextBlock>("BookTitle").Text = "正在打开 " + Path.GetFileNameWithoutExtension(path) + "…";
                var loaded = await Task.Run(() => Novel.Read(path, encoding, db, token), token);
                if (token.IsCancellationRequested) return;
                reflow.Cancel(); searching.Cancel(); queryTimer.Stop(); resize.Stop(); save.Stop(); paper.Reset();
                Save(); CloseComic(); book = loaded; chosenEncoding = encoding; layout = null; paper.Page = null; navVersion++;
                anchor = old == null ? book.StartOf(0) : book.RestorePosition(old.Position, old.Quote);
                chapter = book.ChapterAt(anchor); pageStart = book.StartOf(chapter); pageNext = -1;
                hit = -1; hitLength = 0; searchOrigin = -1; selectedHit = -1; matches.Clear();
                Get<TextBox>("SearchInput").Clear(); queryTimer.Stop(); queryText = ""; ListHits(0);
                Get<Grid>("Shelf").Visibility = Visibility.Collapsed; Get<Grid>("Reader").Visibility = Visibility.Visible;
                HideSettings(); Tab(false); BuildContents(); SetSide(sideVisible);
                Get<TextBlock>("BookTitle").Text = Path.GetFileNameWithoutExtension(path);
                Get<Button>("SettingsButton").IsEnabled = true;
                Window.Title = Path.GetFileNameWithoutExtension(path) + " · 书间";
                Window.UpdateLayout(); Rebuild(anchor); Save(); paper.Focus();
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { if (!token.IsCancellationRequested) { RestoreBookTitle(); Error("打开失败：" + e.Message); } }
        }
        void Save()
        {
            if (comic != null) { SaveComic(); return; }
            if (book == null) return;
            int at = Math.Min(book.Text.Length - 1, Math.Max(0, anchor));
            db.Save(new BookEntry { Path = book.Path, Position = at, Quote = book.Text.Substring(at, Math.Min(48, book.Text.Length - at)),
                Chapter = book.Chapters[book.ChapterAt(at)].Title, Encoding = chosenEncoding });
        }
        void FontBy(int delta)
        {
            int next = Math.Max(14, Math.Min(42, fontSize + delta)); if (next == fontSize) return;
            fontSize = next; Get<TextBlock>("SizeValue").Text = next.ToString(); db.Set("size", next.ToString()); Rebuild(anchor);
        }
        void ApplyColor(Color color, bool persist)
        {
            paperColor = color; paper.Paper = color;
            double luminance = (.2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B));
            ink = new SolidColorBrush(luminance > .179 ? Color.FromRgb(18, 24, 21) : Color.FromRgb(253, 253, 246));
            ink.Freeze();
            Get<Border>("PaperFrame").Background = new SolidColorBrush(color);
            if (persist) db.Set("paper", color.ToString());
            if (layout != null && paper.Page != null) { paper.Reset(); Paint(pageStart); } else paper.InvalidateVisual();
        }
        static double Linear(byte value) { double c = value / 255.0; return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4); }
        void PickColor()
        {
            using (var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(paperColor.R, paperColor.G, paperColor.B) })
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) ApplyColor(Color.FromRgb(dialog.Color.R, dialog.Color.G, dialog.Color.B), true);
        }
        void ToggleSettings()
        {
            if (comic != null)
            {
                var options = Get<Border>("ComicOptions");
                options.Visibility = options.IsVisible ? Visibility.Collapsed : Visibility.Visible;
                return;
            }
            if (book == null) return;
            var panel = Get<Border>("Options");
            panel.Visibility = panel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            if (panel.Visibility == Visibility.Visible)
            {
                Get<ComboBox>("Encodings").SelectedIndex = Math.Max(0, Array.IndexOf(codes, chosenEncoding)); PreviewEncoding();
            }
        }
        void HideSettings()
        {
            Get<Border>("Options").Visibility = Visibility.Collapsed;
            Get<Border>("ComicOptions").Visibility = Visibility.Collapsed;
        }
        void SetFullScreen(bool enable)
        {
            if (fullScreen == enable || (enable && book == null && comic == null)) return;
            HideSettings();
            SetWindowFullScreen(enable);
            MovePaper(paper, enable ? "FullScreenNovelHost" : "PaperHost");
            MovePaper(comicPaper, enable ? "FullScreenComicHost" : "ComicPaperHost");
            Get<Grid>("WindowedLayout").Visibility = enable ? Visibility.Collapsed : Visibility.Visible;
            Get<Grid>("FullScreenLayout").Visibility = enable ? Visibility.Visible : Visibility.Collapsed;
            (comic == null ? paper : comicPaper).Focus();
        }
        void MovePaper(PaperSurface surface, string host)
        {
            surface.Reset();
            ((Grid)surface.Parent).Children.Remove(surface);
            Get<Grid>(host).Children.Add(surface);
        }
        void PreviewEncoding()
        {
            int i = Get<ComboBox>("Encodings").SelectedIndex;
            if (book == null || i < 0) return;
            try
            {
                byte[] bytes; using (var stream = File.OpenRead(book.Path)) using (var r = new BinaryReader(stream)) bytes = r.ReadBytes(8192);
                var enc = codes[i] == 0 ? Encoding.GetEncoding(chosenEncoding == 0 ? book.CodePage : Novel.Detect(bytes).CodePage) : Encoding.GetEncoding(codes[i]);
                var preview = enc.GetString(bytes).TrimStart('\uFEFF','-','\r','\n',' ').Replace("\r", "").Replace("\n"," ").Trim();
                Get<TextBlock>("EncodingPreview").Text = enc.WebName + "　" + preview.Substring(0, Math.Min(100, preview.Length));
            }
            catch (IOException e) { Get<TextBlock>("EncodingPreview").Text = e.Message; }
        }
        void SetSide(bool show)
        {
            sideVisible = show;
            Get<ColumnDefinition>("SideWidth").Width = new GridLength(show ? 255 : 0);
            Get<Border>("Side").Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("ToggleSide").Content = show ? "收起侧栏" : "目录 / 搜索";
            if (show && !searchMode) RevealSelected();
        }
        void Tab(bool search)
        {
            if (searchMode && !search) searchOrigin = -1;
            searchMode = search;
            if (search && searchOrigin < 0) searchOrigin = anchor;
            Get<TreeView>("Contents").Visibility = search ? Visibility.Collapsed : Visibility.Visible;
            Get<Grid>("SearchPanel").Visibility = search ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("ContentsTab").FontWeight = search ? FontWeights.Normal : FontWeights.Bold;
            Get<Button>("SearchTab").FontWeight = search ? FontWeights.Bold : FontWeights.Normal;
            if (search) { SetSide(true); Get<TextBox>("SearchInput").Focus(); }
            else RevealSelected();
        }
        void KeyPressed(object sender, KeyEventArgs e)
        {
            bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
            if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.F11 && (book != null || comic != null))
            {
                if (!e.IsRepeat) SetFullScreen(!fullScreen);
            }
            else if (fullScreen && e.Key == Key.Escape) SetFullScreen(false);
            else if (ctrl && e.Key == Key.O) PickFile();
            else if (comic != null) { ComicKey(e); return; }
            else if (!IsReader || book == null) return;
            else if (ctrl && e.Key == Key.F) { SetFullScreen(false); Tab(true); Get<TextBox>("SearchInput").SelectAll(); }
            else if (e.Key == Key.Escape) { HideSettings(); if (searchMode) Tab(false); paper.Focus(); }
            else if (e.Key == Key.F3) MoveHit((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
            else if (Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is ComboBox || Get<Border>("Options").IsVisible) return;
            else if (e.Key == Key.PageDown || e.Key == Key.Right) paper.Turn(1);
            else if (e.Key == Key.PageUp || e.Key == Key.Left) paper.Turn(-1);
            else return;
            e.Handled = true;
        }
        void Error(string text) { if (!closing) MessageBox.Show(Window, text, "书间", MessageBoxButton.OK, MessageBoxImage.Information); }
    }
}
