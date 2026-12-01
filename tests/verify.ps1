param([string]$Sample, [string]$Preview)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$Sample) { $Sample = (Get-ChildItem -LiteralPath (Join-Path $root 'ziliao') -Filter *.txt | Select-Object -First 1).FullName }
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
[void][Reflection.Assembly]::LoadFrom((Join-Path $root 'Shujian.exe'))
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('shujian-verify-' + [guid]::NewGuid().ToString('N'))
$db = [Shujian.Store]::new($tmp)
$token = [Threading.CancellationToken]::None
function Check($condition, $name) { if (!$condition) { throw "FAIL $name" }; Write-Host "PASS $name" }
function Pump {
    $frame = [Windows.Threading.DispatcherFrame]::new()
    $stop = [Action]{ $frame.Continue = $false }
    [void][Windows.Threading.Dispatcher]::CurrentDispatcher.BeginInvoke([Windows.Threading.DispatcherPriority]::ApplicationIdle, $stop)
    [Windows.Threading.Dispatcher]::PushFrame($frame)
    Start-Sleep -Milliseconds 15
}
function Until([scriptblock]$when, [string]$name) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while (!(& $when) -and $watch.Elapsed.TotalSeconds -lt 65) { Pump }
    Check (& $when) $name
}
function Settle([int]$milliseconds) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $milliseconds) { Pump }
}
function Control($name) { $ui.Window.FindName($name) }
function Click($name) { (Control $name).RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent)) }
function Arrange {
    $ui.Window.Content.Measure([Windows.Size]::new(1150,760))
    $ui.Window.Content.Arrange([Windows.Rect]::new(0,0,1150,760))
    $ui.Window.Content.UpdateLayout()
}
function Screenshot($path) {
    Arrange
    $image = [Windows.Media.Imaging.RenderTargetBitmap]::new(1150,760,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $image.Render($ui.Window.Content)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($image))
    $f = [IO.File]::Create($path)
    try { $encoder.Save($f) } finally { $f.Dispose() }
}
$b = [Shujian.Novel]::Read($Sample,0,$db,$token)
$ch = $b.Chapters.FindIndex([System.Predicate[Shujian.Chapter]]{param($c) $c.Title -match '第六百零九章.*尸魈'})
Check ($b.CodePage -eq 65001 -and $ch -gt 0 -and $b.Chapters[$ch].Volume -match '第五卷') 'sample encoding and combined volume/chapter title'
Check ($b.Chapters.Exists([System.Predicate[Shujian.Chapter]]{param($c) $c.Title -match '^一百三十三章'})) 'heading with missing ordinal prefix'
$hits = $b.Find('七玄门',$token)
Check ($hits.Count -gt 80) 'full-book exact search'
$p = [Shujian.Pagination]::new($b,800,620,22)
$p.Finish($token)
Check ($p.Prefix[-1] -gt $b.Chapters.Count) 'full-book page index'
$g = [Shujian.Pagination]::new($b,800,620,22)
Check ($g.Load($p.ToBytes())) 'page index cache read'
$g.Finish($token)
Check ($g.Prefix[-1] -eq $p.Prefix[-1]) 'cached page total'
foreach ($page in @(0,1,($p.Pages[$ch].Count - 1))) {
    $end = 0
    $start = $p.Pages[$ch][$page]
    $drawing = $p.Draw($ch,$start,[Windows.Media.Brushes]::Black,$start,2,[ref]$end)
    $expected = if ($page + 1 -lt $p.Pages[$ch].Count) { $p.Pages[$ch][$page + 1] } else { -1 }
    Check ($end -eq $expected -and !$drawing.Bounds.IsEmpty) "actual painted page matches index ($page)"
}
foreach ($pair in @(@(54936,'第一章 山河'),@(950,'第一章 臺灣'),@(1200,'第一章 山河'),@(1201,'第一章 山河'))) {
    $file = Join-Path $tmp ("fixture-" + $pair[0] + ".txt")
    [IO.File]::WriteAllText($file,($pair[1] + "`r`n" + $pair[1]),[Text.Encoding]::GetEncoding([int]$pair[0]))
    $fixture = [Shujian.Novel]::Read($file,[int]$pair[0],$db,$token)
    Check ($fixture.Text.StartsWith($pair[1])) "decoder $($pair[0])"
}
$plainFile = Join-Path $tmp 'plain.txt'
[IO.File]::WriteAllText($plainFile,('一段没有标题的正文。' * 1500),[Text.UTF8Encoding]::new($false))
$plain = [Shujian.Novel]::Read($plainFile,0,$db,$token)
$plainPages = [Shujian.Pagination]::new($plain,620,400,26).ChapterPages(0,$token)
Check ($plain.Chapters.Count -eq 1 -and $plain.Chapters[0].Title -eq '正文' -and $plainPages.Length -gt 1) 'plain text without chapters and one long paragraph'
$traditional = [Text.Encoding]::GetEncoding(950).GetBytes('第一章 這是一個關於山林和國家的傳說。')
Check ([Shujian.Novel]::Detect($traditional).CodePage -eq 950) 'traditional Chinese legacy detection'
$simplified = [Text.Encoding]::GetEncoding(936).GetBytes('第一章 这是一个关于山林和国家的传说。')
Check ([Shujian.Novel]::Detect($simplified).CodePage -eq 54936) 'simplified Chinese legacy detection'
$ui = [Shujian.ReaderWindow]::new($db)
Arrange
$ui.Start($Sample)
Until { Arrange; (Control 'PageInput').Text -match '^\d+$' -and (Control 'TotalPages').Text -match '\d' } 'open novel from application entry point'
$surface = (Control 'PaperHost').Children[0]
$tree = Control 'Contents'
$node = $tree.ItemsSource | ForEach-Object Children | Where-Object { $_.Index -eq $ch }
$node.Parent.Expanded = $true
$node.Selected = $true
# Headless WPF has no realized tree container for a distant virtualized row.
$tree.RaiseEvent([Windows.RoutedPropertyChangedEventArgs[object]]::new($null,$node,[Windows.Controls.TreeView]::SelectedItemChangedEvent))
Until { (Control 'ChapterTitle').Text -match '尸魈' } 'navigate to chapter from contents'
Settle 200
if ($Preview) { Screenshot $Preview }
Click 'SearchTab'
(Control 'SearchInput').Text = '七玄门'
Until { (Control 'Results').Items.Count -gt 0 } 'search results populate in reading window'
Click 'NextHit'
Until { (Control 'ChapterTitle').Text -eq $b.Chapters[$b.ChapterAt($hits[0])].Title } 'search hit navigates to its chapter'
Click 'ReturnHit'
Until { (Control 'ChapterTitle').Text -match '尸魈' } 'return to pre-search position'
Click 'Larger'
Until { (Control 'SizeValue').Text -eq '24' -and (Control 'PageInput').IsEnabled } 'reflow after changing font size'
$previousPage = [int](Control 'PageInput').Text
Click 'DarkPaper'
Check ($surface.Paper.R -lt 80 -and [int](Control 'PageInput').Text -eq $previousPage) 'theme change preserves pagination'
$w = $surface.ActualWidth
$h = $surface.ActualHeight
$origin = [Windows.Point]::new(($w - 6),($h - 7))
Check ($surface.BeginDrag($origin)) 'grab lower right paper corner'
$near = [Windows.Point]::new(($w - 50),($h - 24))
$surface.DragTo($near)
$surface.EndDrag($near)
Settle 400
Check ([int](Control 'PageInput').Text -eq $previousPage) 'short drag springs back to same page'
Check ($surface.BeginDrag($origin)) 'grab paper corner again'
$across = [Windows.Point]::new(($w * .45),($h * .75))
$surface.DragTo($across)
if ($Preview) { Screenshot ([IO.Path]::ChangeExtension($Preview, 'fold.png')) }
$surface.EndDrag($across)
Until { [int](Control 'PageInput').Text -eq ($previousPage + 1) } 'long corner drag completes page turn'
Click 'PrevPage'
Until { [int](Control 'PageInput').Text -eq $previousPage } 'animated previous page completes'
Click 'NextPage'
Until { [int](Control 'PageInput').Text -eq ($previousPage + 1) } 'return to second page of chapter'
$ui.Window.Close()
$closed = $db.Books()[0]
Check ($closed.Quote.Length -gt 0 -and $closed.Chapter -match '尸魈') 'close persists text anchor'
$ui = [Shujian.ReaderWindow]::new($db)
Arrange
$ui.Start($null)
Until { Arrange; (Control 'ChapterTitle').Text -match '尸魈' -and (Control 'PageInput').Text -match '^\d+$' } 'relaunch resumes last book'
Check ([int](Control 'PageInput').Text -eq ($previousPage + 1) -and (Control 'SizeValue').Text -eq '24') 'same page and font after relaunch'
$savedAnchor = $db.Books()[0].Position
Click 'Larger'
Until { (Control 'SizeValue').Text -eq '26' -and (Control 'PageInput').IsEnabled } 'reflow from middle of chapter'
Click 'ToggleSide'
Arrange
Settle 300
Until { (Control 'PageInput').IsEnabled } 'reflow after sidebar changes page width'
$paper = (Control 'PaperHost').Children[0]
$resized = [Shujian.Pagination]::new($b,[int]$paper.ActualWidth,[int]$paper.ActualHeight,26)
$resized.Finish($token)
$at = $b.ChapterAt([int]$savedAnchor)
$pages = $resized.Pages[$at]
$idx = [Array]::BinarySearch($pages,[int]$savedAnchor)
if ($idx -lt 0) { $idx = (-bnot $idx) - 1 }
Check ([int](Control 'PageInput').Text -eq ($resized.Prefix[$at] + $idx + 1)) 'font and width changes keep original text on screen'
$windowStyle = $ui.Window.WindowStyle
$windowedHeight = $paper.ActualHeight
$windowedPage = (Control 'PageInput').Text
Click 'FullScreenButton'
Arrange
Check ($ui.Window.WindowStyle -eq 'None' -and $paper.ActualHeight -gt $windowedHeight -and
    (Control 'ExitFullScreenButton').Visibility -eq 'Visible') 'novel enters full screen and expands the page'
$fullscreenLayout = [Shujian.Pagination]::new($b,[int]$paper.ActualWidth,[int]$paper.ActualHeight,26)
$starts = $fullscreenLayout.ChapterPages($at,$token)
$expectedStart = $starts | Where-Object { $_ -le $savedAnchor } | Select-Object -Last 1
$startField = $ui.GetType().GetField('pageStart',[Reflection.BindingFlags]'Instance, NonPublic')
Settle 250
Until { $paper.Page -ne $null -and $startField.GetValue($ui) -eq $expectedStart } 'full-screen novel page contains the original text anchor'
Click 'ExitFullScreenButton'
Arrange
Settle 250
Until { (Control 'PageInput').Text -eq $windowedPage -and (Control 'PageInput').IsEnabled } 'exiting full screen restores the novel page'
Check ($ui.Window.WindowStyle -eq $windowStyle -and $paper.ActualHeight -eq $windowedHeight -and
    (Control 'Side').Visibility -eq 'Collapsed') 'novel restores window chrome and the previously collapsed sidebar'
(Control 'PageInput').Text = [string]$resized.Prefix[-1]
$ui.GetType().GetMethod('JumpPage',[Reflection.BindingFlags]'Instance, NonPublic').Invoke($ui,@())
Until { (Control 'ChapterTitle').Text -eq $b.Chapters[$b.Chapters.Count - 1].Title } 'jump to last global page'
Check (!(Control 'NextPage').IsEnabled) 'last page boundary'
$ui.Window.Close()
Write-Host "Sample: $($b.Chapters.Count) contents entries, $($p.Prefix[-1]) pages at 800 x 620 / 22 DIP, $($hits.Count) search matches."
