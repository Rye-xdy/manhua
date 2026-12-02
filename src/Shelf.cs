using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Shujian
{
    public sealed partial class ReaderWindow
    {
        const string ShelfRootName = "书架首页";
        enum ShelfAction { None, Create, Move, Remove }

        sealed class ShelfRow
        {
            public ShelfFolder Folder { get; set; }
            public BookEntry Book { get; set; }
            public string Detail { get; set; }
            public int BookCount { get; set; }
            public bool IsFolder { get { return Book == null; } }
            public string Name { get { return IsFolder ? Folder.Name : Book.Name; } }
            public string Hint { get { return IsFolder ? "目录 · " + Name : Book.Path; } }
        }

        readonly List<ShelfRow> shelfRows = new List<ShelfRow>();
        List<ShelfFolder> shelfFolders = new List<ShelfFolder>();
        long shelfFolderId;
        ShelfAction shelfAction;

        ShelfRow SelectedShelfRow { get { return Get<ListBox>("ShelfList").SelectedItem as ShelfRow; } }
        string ShelfQuery { get { return Get<TextBox>("ShelfSearch").Text.Trim(); } }

        void SetupShelf()
        {
            var list = Get<ListBox>("ShelfList");
            list.SelectionChanged += delegate { CloseShelfEditor(); UpdateShelfActions(); };
            list.MouseDoubleClick += delegate(object sender, MouseButtonEventArgs e) {
                if (e.ChangedButton == MouseButton.Left &&
                    ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) is ListBoxItem)
                { OpenSelected(); e.Handled = true; }
            };
            list.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Enter) { OpenSelected(); e.Handled = true; }
            };
            Get<TextBox>("ShelfSearch").TextChanged += delegate { RenderShelf(); };
            Button("ShelfClear", delegate { Get<TextBox>("ShelfSearch").Clear(); Get<TextBox>("ShelfSearch").Focus(); });
            Button("ShelfBack", delegate { BrowseShelf(0); });
            Button("ShelfNewFolder", delegate { BeginShelfAction(ShelfAction.Create); });
            Button("ShelfMove", delegate { BeginShelfAction(ShelfAction.Move); });
            Button("ShelfRemove", delegate { BeginShelfAction(ShelfAction.Remove); });
            Button("ShelfConfirm", ConfirmShelfAction);
            Button("ShelfCancel", delegate { CloseShelfEditor(); list.Focus(); });
            Get<TextBox>("ShelfFolderName").KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Enter) { ConfirmShelfAction(); e.Handled = true; }
            };
        }

        long NewBookFolder()
        {
            return Get<Grid>("Shelf").Visibility == Visibility.Visible && ShelfQuery.Length == 0 ? shelfFolderId : 0;
        }

        void ReloadShelf()
        {
            shelfFolders = db.Folders();
            var foldersById = shelfFolders.ToDictionary(f => f.Id);
            if (!foldersById.ContainsKey(shelfFolderId)) shelfFolderId = 0;
            var books = db.Books();
            var byFolder = books.ToLookup(b => b.FolderId);
            shelfRows.Clear();
            foreach (var folder in shelfFolders)
            {
                int count = byFolder[folder.Id].Count();
                shelfRows.Add(new ShelfRow { Folder = folder, BookCount = count, Detail = "目录 · " + count + " 本书" });
            }
            foreach (var entry in books)
            {
                ShelfFolder folder;
                foldersById.TryGetValue(entry.FolderId, out folder);
                string location = folder == null ? ShelfRootName : folder.Name;
                string detail = String.IsNullOrEmpty(entry.Detail) ? location : location + " · " + entry.Detail;
                shelfRows.Add(new ShelfRow { Folder = folder, Book = entry, Detail = detail });
            }
            RenderShelf();
        }

        void RenderShelf()
        {
            CloseShelfEditor();
            string query = ShelfQuery;
            bool searchingShelf = query.Length > 0;
            var current = shelfFolders.FirstOrDefault(f => f.Id == shelfFolderId);
            var visible = searchingShelf
                ? shelfRows.Where(r => Store.MatchesName(r.Name, query)).ToList()
                : shelfRows.Where(r => r.IsFolder ? current == null : r.Book.FolderId == shelfFolderId).ToList();
            Get<ListBox>("ShelfList").ItemsSource = visible;
            Get<TextBlock>("ShelfTitle").Text = searchingShelf ? "搜索结果" : current == null ? "我的书架" : current.Name;
            Get<Button>("ShelfBack").Visibility = searchingShelf || current != null ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("ShelfClear").Visibility = Get<TextBox>("ShelfSearch").Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            bool firstUse = shelfRows.Count == 0 && !searchingShelf;
            Get<StackPanel>("EmptyShelf").Visibility = firstUse ? Visibility.Visible : Visibility.Collapsed;
            var empty = Get<TextBlock>("ShelfEmptyMessage");
            empty.Visibility = visible.Count == 0 && !firstUse ? Visibility.Visible : Visibility.Collapsed;
            empty.Text = searchingShelf ? "没有找到匹配的书籍或目录。" : "目录里还没有书。可打开本地新书，或从书架选择书籍移入。";
            var counted = !searchingShelf && current == null ? shelfRows : visible;
            int folders = counted.Count(r => r.IsFolder);
            string summary = (counted.Count - folders) + " 本书";
            if (searchingShelf || current == null) summary += " · " + folders + " 个目录";
            Get<TextBlock>("ShelfCaption").Text = firstUse ? "选择本地 TXT 小说或 EPUB 漫画，也可以将文件拖到窗口中。"
                : (searchingShelf ? "全书架匹配　" : "") + summary;
            UpdateShelfActions();
        }

        void UpdateShelfActions()
        {
            var row = SelectedShelfRow;
            var move = Get<Button>("ShelfMove");
            move.IsEnabled = row != null && !row.IsFolder && shelfFolders.Count > 0;
            move.ToolTip = shelfFolders.Count == 0 ? "先新建目录，再选择要移入的书籍" : "将选中的书籍移动到其他目录或书架首页";
            var remove = Get<Button>("ShelfRemove");
            remove.IsEnabled = row != null && (!row.IsFolder || row.BookCount == 0);
            remove.ToolTip = row != null && row.IsFolder ? "目录清空后可以移除" : "从书架移除书籍并保留本地文件";
        }

        void BrowseShelf(long folderId)
        {
            opening.Cancel();
            RestoreBookTitle();
            shelfFolderId = folderId;
            var search = Get<TextBox>("ShelfSearch");
            if (search.Text.Length > 0) search.Clear(); else RenderShelf();
            Get<ListBox>("ShelfList").Focus();
        }

        void OpenSelected()
        {
            var row = SelectedShelfRow;
            if (row == null) return;
            if (row.IsFolder) BrowseShelf(row.Folder.Id);
            else { CloseShelfEditor(); OpenFile(row.Book.Path, null); }
        }

        void CloseShelfEditor()
        {
            shelfAction = ShelfAction.None;
            Get<FrameworkElement>("ShelfEditor").Visibility = Visibility.Collapsed;
        }

        void BeginShelfAction(ShelfAction action)
        {
            var row = SelectedShelfRow;
            if (action == ShelfAction.Move && !Get<Button>("ShelfMove").IsEnabled) return;
            if (action == ShelfAction.Remove && !Get<Button>("ShelfRemove").IsEnabled) return;
            opening.Cancel();
            RestoreBookTitle();
            shelfAction = action;
            var name = Get<TextBox>("ShelfFolderName");
            var destination = Get<ComboBox>("ShelfDestination");
            var prompt = Get<TextBlock>("ShelfPrompt");
            var confirm = Get<Button>("ShelfConfirm");
            Get<FrameworkElement>("ShelfEditor").Visibility = Visibility.Visible;
            name.Visibility = action == ShelfAction.Create ? Visibility.Visible : Visibility.Collapsed;
            destination.Visibility = action == ShelfAction.Move ? Visibility.Visible : Visibility.Collapsed;
            if (action == ShelfAction.Create)
            {
                prompt.Text = shelfFolderId == 0 ? "新目录名称" : "书架首页的新目录名称"; confirm.Content = "创建";
                name.Clear(); name.Focus();
            }
            else if (action == ShelfAction.Move)
            {
                prompt.Text = "将《" + row.Name + "》移至"; confirm.Content = "移动";
                var root = new ShelfFolder { Id = 0, Name = ShelfRootName + "（未归档）" };
                destination.ItemsSource = new[] { root }.Concat(shelfFolders).Where(f => f.Id != row.Book.FolderId).ToList();
                destination.SelectedIndex = 0; destination.Focus();
            }
            else
            {
                prompt.Text = row.IsFolder ? "移除空目录「" + row.Name + "」？"
                    : "移除《" + row.Name + "》及其阅读进度？本地文件会保留。";
                confirm.Content = "确认移除"; Get<Button>("ShelfCancel").Focus();
            }
        }

        void ConfirmShelfAction()
        {
            var row = SelectedShelfRow;
            string notice;
            long created = 0;
            try
            {
                switch (shelfAction)
                {
                    case ShelfAction.Create:
                        var folder = db.CreateFolder(Get<TextBox>("ShelfFolderName").Text);
                        created = folder.Id;
                        shelfFolderId = 0;
                        Get<TextBox>("ShelfSearch").Clear();
                        notice = "已新建目录「" + folder.Name + "」。";
                        break;
                    case ShelfAction.Move:
                        var destination = Get<ComboBox>("ShelfDestination").SelectedItem as ShelfFolder;
                        if (row == null || row.IsFolder || destination == null) return;
                        db.MoveBook(row.Book.Path, destination.Id);
                        notice = "已将《" + row.Name + "》移至「" + destination.Name + "」。";
                        break;
                    case ShelfAction.Remove:
                        if (row == null) return;
                        if (row.IsFolder) db.RemoveEmptyFolder(row.Folder.Id); else db.RemoveBook(row.Book.Path);
                        notice = row.IsFolder ? "已移除空目录「" + row.Name + "」。" : "已从书架移除《" + row.Name + "》。";
                        break;
                    default: return;
                }
                ReloadShelf();
            }
            catch (ArgumentException e) { Get<TextBlock>("ShelfCaption").Text = e.Message; return; }
            catch (InvalidOperationException e) { Get<TextBlock>("ShelfCaption").Text = e.Message; return; }
            catch (IOException e) { Get<TextBlock>("ShelfCaption").Text = "书架更新失败：" + e.Message; return; }
            var list = Get<ListBox>("ShelfList");
            if (created != 0)
            {
                list.SelectedItem = shelfRows.FirstOrDefault(r => r.IsFolder && r.Folder.Id == created);
                if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
            }
            Get<TextBlock>("ShelfCaption").Text = notice;
            list.Focus();
        }

        void ShelfKey(KeyEventArgs e)
        {
            var search = Get<TextBox>("ShelfSearch");
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
            { CloseShelfEditor(); search.Focus(); search.SelectAll(); }
            else if (e.Key == Key.Escape && shelfAction != ShelfAction.None)
            { CloseShelfEditor(); Get<ListBox>("ShelfList").Focus(); }
            else if (e.Key == Key.Escape && search.Text.Length > 0) search.Clear();
            else return;
            e.Handled = true;
        }
    }
}
