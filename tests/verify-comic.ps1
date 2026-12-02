param([string]$Preview)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$sample = (Get-ChildItem -LiteralPath (Join-Path $root 'ziliao') -Filter '*卷04.epub' | Select-Object -First 1).FullName
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
[void][Reflection.Assembly]::LoadFrom((Join-Path $root 'Shujian.exe'))
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('shujian-comic-' + [guid]::NewGuid().ToString('N'))
$db = [Shujian.Store]::new($tmp)
$token = [Threading.CancellationToken]::None
function Check($condition, $name) { if (!$condition) { throw "FAIL $name" }; Write-Host "PASS $name" }
function Pump {
    $frame = [Windows.Threading.DispatcherFrame]::new()
    $stop = [Action]{ $frame.Continue = $false }
    [void][Windows.Threading.Dispatcher]::CurrentDispatcher.BeginInvoke([Windows.Threading.DispatcherPriority]::ApplicationIdle, $stop)
    [Windows.Threading.Dispatcher]::PushFrame($frame)
    Start-Sleep -Milliseconds 16
}
function Until([scriptblock]$when, [string]$name) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while (!(& $when) -and $watch.Elapsed.TotalSeconds -lt 15) { Pump }
    Check (& $when) $name
}
function Control($name) { $ui.Window.FindName($name) }
function Call($name, [object[]]$argsList) { $ui.GetType().GetMethod($name,[Reflection.BindingFlags]'Instance, NonPublic').Invoke($ui,$argsList) }
function Click($name) { (Control $name).RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent)) }
function PressKey($target, [Windows.Input.Key]$key) {
    $handle = [Windows.Interop.WindowInteropHelper]::new($ui.Window).EnsureHandle()
    $source = [Windows.Interop.HwndSource]::FromHwnd($handle)
    $event = [Windows.Input.KeyEventArgs]::new([Windows.Input.Keyboard]::PrimaryDevice,$source,[Environment]::TickCount,$key)
    $event.RoutedEvent = [Windows.Input.Keyboard]::PreviewKeyDownEvent
    $target.RaiseEvent($event)
}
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
function ShowPage([int]$number) { Call 'SetComicPage' @([int]($number - 1)) }
function View {
    $layout = $ui.GetType().GetField('comicLayout',[Reflection.BindingFlags]'Instance, NonPublic').GetValue($ui)
    $page = [int](Control 'ComicPageInput').Text - 1
    $spread = $layout.Spreads[$layout.SpreadAt($page)]
    $rtl = $layout.RightToLeftFor($spread)
    "$($spread.Left($rtl) + 1),$($spread.Right($rtl) + 1)"
}
function Ranges($layout, $limit) {
    ($layout.Spreads | Select-Object -First $limit | ForEach-Object { "$($_.First + 1)-$($_.Last + 1)" }) -join '|'
}
$c = [Shujian.Comic]::Read($sample,$token)
Check ($c.Pages.Count -eq 231 -and $c.RightToLeft -and $c.Pages[0].Cover -and $c.Contents.Count -gt 0) 'EPUB spine, cover and NCX'
Check ($c.Pages[3].Side -eq [Shujian.PageSide]::Right -and $c.Pages[4].Side -eq [Shujian.PageSide]::Left) 'original physical page markers'
$none = [Shujian.ComicPair[]]@()
$l = [Shujian.ComicLayout]::new($c,$true,$true,$none)
Check ((Ranges $l 4) -eq '1-1|2-3|4-5|6-7') 'cover and baseline pairing'
$edit = [Shujian.ComicPair]@{ First = 4 }
$l = [Shujian.ComicLayout]::new($c,$true,$true,[Shujian.ComicPair[]]@($edit))
Check ((Ranges $l 7) -eq '1-1|2-3|4-4|5-6|7-7|8-9|10-11') 'local change splits only the two affected spreads'
$edit.FromHere = $true
$l = [Shujian.ComicLayout]::new($c,$true,$true,[Shujian.ComicPair[]]@($edit))
Check ((Ranges $l 7) -eq '1-1|2-3|4-4|5-6|7-8|9-10|11-12') 'tail pairing shifts following pages'
for ($page = 0; $page -lt $c.Pages.Count; $page++) {
    $group = $l.Spreads[$l.SpreadAt($page)]
    if ($page -lt $group.First -or $page -gt $group.Last) { throw 'Page omitted by manual pairing' }
}
Check (($l.Spreads | ForEach-Object { $_.Last - $_.First + 1 } | Measure-Object -Sum).Sum -eq 231) 'no skipped or repeated original pages'
$fixture = [Shujian.Comic]::new()
$fixture.Pages.Add([Shujian.ComicPage]@{ Side = [Shujian.PageSide]::Center })
$fixture.Pages.Add([Shujian.ComicPage]::new())
$fixture.Pages.Add([Shujian.ComicPage]@{ Wide = $true })
$l = [Shujian.ComicLayout]::new($fixture,$true,$false,[Shujian.ComicPair[]]@([Shujian.ComicPair]@{First=0}))
Check ((Ranges $l 3) -eq '1-2|3-3' -and ![Shujian.ComicLayout]::CanPair($fixture,1)) 'manual placement overrides center metadata but keeps integrated spreads intact'

$ui = [Shujian.ReaderWindow]::new($db)
Arrange
$ui.Start($sample)
Until { Arrange; (Control 'ComicTotal').Text -eq '/ 231' } 'open through shared file entry point'
$surface = (Control 'ComicPaperHost').Children[0]
Check ($surface.Page.Children.Count -eq 1 -and [int](Control 'ComicPageInput').Text -eq 1) 'cover is rendered alone'
ShowPage 4
Check ((View) -eq '5,4' -and $surface.Page.Children.Count -eq 2) 'original right-opening spread'
if ($Preview) { Screenshot $Preview }
$rect = $surface.BookBounds
$anchor = [Windows.Point]::new(($rect.Left + $rect.Width * .32),($rect.Top + $rect.Height * .35))
Call 'ZoomComicAt' @($anchor,120)
$zoom = $surface.Page.Transform.Value
Check (($zoom.Transform($anchor) - $anchor).Length -lt .01 -and (Control 'ComicFit').Content -eq '120%') 'wheel zoom keeps the pointed-at image position fixed'
Call 'ZoomComicAt' @($anchor,120)
$secondAnchor = [Windows.Point]::new(($rect.Left + $rect.Width * .58),($rect.Top + $rect.Height * .42))
$before = $surface.Page.Transform.Value
$before.Invert()
$underPointer = $before.Transform($secondAnchor)
Call 'ZoomComicAt' @($secondAnchor,-120)
$zoom = $surface.Page.Transform.Value
Check (($zoom.Transform($underPointer) - $secondAnchor).Length -lt .01 -and (Control 'ComicFit').Content -eq '120%') 'zooming out also keeps the new pointer position fixed'
Call 'PanComic' @([Windows.Vector]::new(30,20))
Check ([Math]::Abs($surface.Page.Transform.Value.OffsetX - $zoom.OffsetX - 30) -lt .01) 'dragging moves a magnified image'
Call 'SelectComicAt' @($surface.Page.Transform.Value.Transform($anchor))
Check ([int](Control 'ComicPageInput').Text -eq 5) 'zoomed hit testing selects the correct side'
if ($Preview) { Screenshot ([IO.Path]::ChangeExtension($Preview,'zoom.png')) }
Click 'ComicFit'
Check ((Control 'ComicFit').Content -eq '100%' -and $surface.Page.Children.Count -eq 2 -and $surface.AllowPageDrag) 'fit restores the ordinary book view and drag-to-turn'
$corner = [Windows.Point]::new(($rect.Left+3),($rect.Bottom-4))
$short = [Windows.Point]::new(($rect.Left+31),($rect.Bottom-15))
Check ($surface.BeginDrag($corner)) 'right-opening book grabs left outer page'
$surface.DragTo($short); $surface.EndDrag($short)
$wait = [Diagnostics.Stopwatch]::StartNew()
while ($wait.ElapsedMilliseconds -lt 280) { Pump }
Check ((View) -eq '5,4') 'short comic drag returns to original spread'
Check ($surface.BeginDrag($corner)) 'grab left page again'
$long = [Windows.Point]::new(($rect.Left + $rect.Width * .47),($rect.Bottom - 75))
$surface.DragTo($long)
if ($Preview) { Screenshot ([IO.Path]::ChangeExtension($Preview,'fold.png')) }
$surface.EndDrag($long)
Until { (View) -eq '7,6' } 'animated right-opening turn reveals left 7 and right 6'
(Control 'ComicDirection').SelectedIndex = 1
Check ((View) -eq '6,7') 'left-opening setting places pages on opposite sides'
Click 'ComicRight'
Until { (View) -eq '8,9' } 'right arrow button advances left-opening book'
ShowPage 5
Call 'ApplyComicPair' @([int]4,$false,$false)
Check ((View) -eq '5,6') 'apply local custom pairing in reading window'
Call 'ApplyComicPair' @([int]4,$false,$true)
Check ((View) -eq '6,5') 'can lock artwork to original sides'
Call 'SelectComicAt' @([Windows.Point]::new(($rect.Left + $rect.Width * .32),($rect.Top + 90)))
Check ([int](Control 'ComicPageInput').Text -eq 6) 'click left page to select its original identity'
$rotationMenu = [Windows.Controls.ContextMenu]::new()
Call 'AddRotationItems' @($rotationMenu,5)
$rotationMenu.Items[2].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.MenuItem]::ClickEvent))
Check ((Call 'ComicAngle' @(5)) -eq 90 -and (Call 'ComicAngle' @(4)) -eq 0 -and
    $surface.Page.Children[0].Transform.Angle -eq 90 -and (View) -eq '6,5') 'clockwise rotation applies to the selected image only'
if ($Preview) { Screenshot ([IO.Path]::ChangeExtension($Preview,'rotate.png')) }
(Control 'ComicMode').SelectedIndex = 0
Check ([int](Control 'ComicPageInput').Text -eq 6 -and $surface.Page.Children.Count -eq 1) 'switch to single page without losing selected page'
$ui.Window.Close()
$ui = [Shujian.ReaderWindow]::new($db)
Arrange
$ui.Start($null)
Until { Arrange; (Control 'ComicTotal').Text -eq '/ 231' } 'reopen last comic automatically'
Check ([int](Control 'ComicPageInput').Text -eq 6 -and (Control 'ComicMode').SelectedIndex -eq 0 -and (Control 'ComicDirection').SelectedIndex -eq 1) 'original page, mode and direction persist'
$surface = (Control 'ComicPaperHost').Children[0]
Check ($surface.Page.Children[0].Transform.Angle -eq 90 -and (Call 'ComicAngle' @(5)) -eq 90) 'rotation persists with the original page'
$rotationMenu = [Windows.Controls.ContextMenu]::new()
Call 'AddRotationItems' @($rotationMenu,5)
$rotationMenu.Items[1].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.MenuItem]::ClickEvent))
Check ((Call 'ComicAngle' @(5)) -eq 0) 'counter-clockwise rotation returns a clockwise page to its original orientation'
(Control 'ComicMode').SelectedIndex = 1
Check ((View) -eq '6,5') 'saved custom pairing and locked sides restored'
Click 'ComicThumbTab'
Arrange
Until { (Control 'ComicThumbs').Items[5].Preview -ne $null } 'load visible thumbnails on demand'
$ui.Window.WindowState = [Windows.WindowState]::Maximized
$windowStyle = $ui.Window.WindowStyle
$windowedWidth = $surface.ActualWidth
$windowedHeight = $surface.ActualHeight
PressKey (Control 'ComicPageInput') F11
Arrange
Check ($ui.Window.WindowStyle -eq 'None' -and $surface.ActualHeight -gt $windowedHeight -and
    $surface.ActualWidth -gt $windowedWidth) 'F11 expands the comic into the space used by its bars and sidebar'
Check ((View) -eq '6,5' -and [int](Control 'ComicPageInput').Text -eq 6) 'full-screen comic keeps the selected original page and custom spread'
PressKey $surface Escape
Arrange
Check ($ui.Window.WindowStyle -eq $windowStyle -and $ui.Window.WindowState -eq 'Maximized' -and
    (Control 'ComicSideWidth').ActualWidth -gt 0 -and (Control 'ComicThumbs').Visibility -eq 'Visible') 'Escape restores the maximized window and comic thumbnails'
Check ((View) -eq '6,5' -and [int](Control 'ComicPageInput').Text -eq 6) 'exiting full screen keeps the current comic spread'
Click 'ShelfButton'
Check ((Control 'Shelf').Visibility -eq [Windows.Visibility]::Visible -and (Control 'ShelfList').Items.Count -eq 1) 'comic appears in shared book shelf'
$ui.Window.Close()
