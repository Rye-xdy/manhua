# Exercise shelf management with a temporary database in the previous reader's format.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
[void][Reflection.Assembly]::LoadFrom((Join-Path $root 'Shujian.exe'))
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('shujian-shelf-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($tmp)

function Check($condition, $name) { if (!$condition) { throw "FAIL $name" }; Write-Host "PASS $name" }
function Control($name) { $ui.Window.FindName($name) }
function Click($name) {
    $button = Control $name
    if (!$button.IsEnabled -or $button.Visibility -ne 'Visible') { throw "Button unavailable: $name" }
    $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
}
function Row($name) { (Control 'ShelfList').Items | Where-Object Name -eq $name }
function SelectRow($name) {
    $row = Row $name
    if (@($row).Count -ne 1 -or $null -eq $row) { throw "Expected one shelf row named $name" }
    (Control 'ShelfList').SelectedItem = $row
}
function InvokeReader($method, [object[]]$arguments) {
    $ui.GetType().GetMethod($method,[Reflection.BindingFlags]'Instance, NonPublic').Invoke($ui,$arguments)
}
function OpenRow($name) { SelectRow $name; InvokeReader 'OpenSelected' @() }
function Entry($path) { $db.Books() | Where-Object Path -eq $path }
function Until([scriptblock]$condition, $name) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while (!(& $condition) -and $watch.Elapsed.TotalSeconds -lt 12) {
        $ui.Window.Content.Measure([Windows.Size]::new(1000,700))
        $ui.Window.Content.Arrange([Windows.Rect]::new(0,0,1000,700))
        $frame = [Windows.Threading.DispatcherFrame]::new()
        [void][Windows.Threading.Dispatcher]::CurrentDispatcher.BeginInvoke(
            [Windows.Threading.DispatcherPriority]::ApplicationIdle,[Action]{ $frame.Continue = $false })
        [Windows.Threading.Dispatcher]::PushFrame($frame)
        Start-Sleep -Milliseconds 15
    }
    Check (& $condition) $name
}

$novel = Join-Path $tmp '云海 Atlas.txt'
$comic = Join-Path $tmp '星河画集.epub'
$story = '第一章 云海' + [Environment]::NewLine + '窗外有雪，漫山皆白。' * 12
[IO.File]::WriteAllText($novel, $story)
$comicState = "direction=1`npair=4"
$file = Join-Path $tmp 'library.sqlite3'
$connectionType = [Shujian.Store].GetNestedType('Connection',[Reflection.BindingFlags]::NonPublic)
$legacy = $connectionType.GetConstructor([type[]]@([string])).Invoke(@([string]$file))
try {
    $legacy.Execute('CREATE TABLE books(path TEXT PRIMARY KEY COLLATE NOCASE, pos INTEGER, quote TEXT, chapter TEXT, encoding INTEGER, touched INTEGER)')
    $legacy.Execute('INSERT INTO books VALUES(?,?,?,?,?,?)', $comic, [int]26, $comicState, '第 27 页', [int]0, [int]10)
    $legacy.Execute('INSERT INTO books VALUES(?,?,?,?,?,?)', $novel, [int]12, '漫山皆白', '第一章 云海', [int]65001, [int]20)
} finally { $legacy.Dispose() }

$db = [Shujian.Store]::new($tmp)
$books = $db.Books()
Check ($books.Count -eq 2 -and $books[0].Path -eq $novel -and $books[0].FolderId -eq 0 -and
    $books[0].Encoding -eq 65001 -and $books[0].Position -eq 12 -and $books[0].Quote -eq '漫山皆白' -and
    $books[1].Position -eq 26 -and $books[1].Quote -ceq $comicState) 'legacy TXT and EPUB progress and recent order survive migration'
$archive = $db.CreateFolder('Atlas 典藏')
$db.MoveBook($novel, $archive.Id)
$db.Save([Shujian.BookEntry]@{Path=$novel; Position=12; Quote='漫山皆白'; Encoding=65001; Chapter='第一章 云海'})
$db = [Shujian.Store]::new($tmp)
Check ((Entry $novel).FolderId -eq $archive.Id) 'saving progress and restarting preserve folder membership'
$inUseRejected = $false
try { $db.RemoveEmptyFolder($archive.Id) } catch { $inUseRejected = $true }
Check ($inUseRejected -and (Entry $novel).FolderId -eq $archive.Id) 'nonempty folder removal preserves membership'

$ui = [Shujian.ReaderWindow]::new($db)
try {
    $ui.Start($null)
    Until { (Control 'Reader').Visibility -eq 'Visible' -and (Control 'BookTitle').Text -eq '云海 Atlas' } 'resume the most recent book inside a folder'
    Click 'ShelfButton'
    Check ((Row 'Atlas 典藏').IsFolder -and (Row '星河画集').Book.Path -eq $comic -and !(Row '云海 Atlas')) 'root lists folders and uncategorized books'
    SelectRow 'Atlas 典藏'
    Check (!(Control 'ShelfRemove').IsEnabled) 'removal is disabled for a folder containing books'
    Click 'ShelfNewFolder'
    (Control 'ShelfFolderName').Text = '   '
    Click 'ShelfConfirm'
    Check ($db.Folders().Count -eq 1 -and (Control 'ShelfEditor').Visibility -eq 'Visible') 'a blank directory name can be corrected in place'
    (Control 'ShelfFolderName').Text = '  ATLAS 典藏 '
    Click 'ShelfConfirm'
    Check ($db.Folders().Count -eq 1 -and (Control 'ShelfEditor').Visibility -eq 'Visible') 'an existing directory name is rejected regardless of case or outer spaces'
    (Control 'ShelfFolderName').Text = '  漫画  '
    Click 'ShelfConfirm'
    $art = $db.Folders() | Where-Object Name -eq '漫画'
    Check ($null -ne $art) 'create a named folder from the shelf'
    (Control 'ShelfSearch').Text = 'aTlAs'
    Check ((Row 'Atlas 典藏').IsFolder -and (Row '云海 Atlas').Book.Path -eq $novel -and !(Row '星河画集')) 'one search finds both the folder and the filed book by name'
    (Control 'ShelfSearch').Text = '找不到'
    Check ((Control 'ShelfList').Items.Count -eq 0) 'search with no matches clears the previous results'
    (Control 'ShelfSearch').Text = '典藏'
    OpenRow 'Atlas 典藏'
    Check ((Row '云海 Atlas').Book.Path -eq $novel -and !(Row '星河画集')) 'opening a folder search result shows its books'

    $newNovel = Join-Path $tmp '春日.txt'
    [IO.File]::WriteAllText($newNovel, $story)
    InvokeReader 'OpenFile' @([string]$newNovel,$null)
    Until { (Control 'Reader').Visibility -eq 'Visible' -and (Control 'BookTitle').Text -eq '春日' } 'open a new local book from inside a folder'
    Click 'ShelfButton'
    Check ((Entry $newNovel).FolderId -eq $archive.Id) 'a newly opened book goes into the current folder'

    # Search works from any folder, including for books with missing source files.
    (Control 'ShelfSearch').Text = '星河'
    SelectRow '星河画集'
    Click 'ShelfMove'
    $destination = Control 'ShelfDestination'
    $destination.SelectedItem = $destination.Items | Where-Object Id -eq $art.Id
    Click 'ShelfConfirm'
    Check ((Entry $comic).FolderId -eq $art.Id -and (Entry $comic).Quote -ceq $comicState) 'move an EPUB from the results without changing its reading state'
    (Control 'ShelfSearch').Text = '漫画'
    OpenRow '漫画'
    SelectRow '星河画集'
    Click 'ShelfMove'
    $destination.SelectedItem = $destination.Items | Where-Object Id -eq 0
    Click 'ShelfConfirm'
    Check ((Entry $comic).FolderId -eq 0 -and !(Row '星河画集')) 'move a book back to the root'
    Click 'ShelfBack'
    Check ((Row '星河画集').Book.Path -eq $comic) 'back returns to the root shelf'
    SelectRow '漫画'
    Click 'ShelfRemove'
    Click 'ShelfConfirm'
    Check (!(Row '漫画') -and $db.Folders().Count -eq 1 -and (Entry $comic).FolderId -eq 0) 'remove an empty folder after moving its last book out'

    (Control 'ShelfSearch').Text = '云海'
    OpenRow '云海 Atlas'
    Until { (Control 'Reader').Visibility -eq 'Visible' -and (Control 'BookTitle').Text -eq '云海 Atlas' } 'open a TXT book directly from global search'
    Click 'ShelfButton'
    (Control 'ShelfSearch').Text = '云海'
    SelectRow '云海 Atlas'
    Click 'ShelfRemove'
    Click 'ShelfCancel'
    Check ($null -ne (Entry $novel)) 'canceling removal preserves the book'
    $other = [Shujian.ReaderWindow]::new([Shujian.Store]::new($tmp))
    try {
        $other.Start($novel)
        Until { $other.Window.FindName('Reader').Visibility -eq 'Visible' -and
            $other.Window.FindName('BookTitle').Text -eq '云海 Atlas' } 'a second reader opens the book before it is removed'
        SelectRow '云海 Atlas'
        Click 'ShelfRemove'
        Click 'ShelfConfirm'
        Check (!(Row '云海 Atlas') -and $null -eq (Entry $novel) -and [IO.File]::ReadAllText($novel) -ceq $story) 'confirmed removal updates search and preserves the source text'
    } finally { $other.Window.Close() }
    Check ($null -eq (Entry $novel)) 'saving progress on close in a second reader leaves the removed book off the shelf'
} finally { $ui.Window.Close() }
$db = [Shujian.Store]::new($tmp)
Check ($null -eq (Entry $novel) -and (Entry $newNovel).FolderId -eq $archive.Id -and
    (Entry $comic).Quote -ceq $comicState -and $db.Folders().Count -eq 1) 'closing and reopening retain the final shelf without restoring a removed book'
$ui = [Shujian.ReaderWindow]::new($db)
try {
    $ui.Start($novel)
    Until { (Control 'Reader').Visibility -eq 'Visible' -and $null -ne (Entry $novel) } 'explicitly opening the removed source adds it to the shelf again'
} finally { $ui.Window.Close() }
