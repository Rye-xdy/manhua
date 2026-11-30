using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Shujian
{
    public sealed partial class ReaderWindow
    {
        readonly Dictionary<int, int> comicRotations = new Dictionary<int, int>();
        DrawingGroup comicArtwork;
        Matrix comicView = Matrix.Identity;
        bool comicPanning, comicPanMoved;
        Point comicPanStart, comicPanPrevious;

        void SetupComicView()
        {
            Button("ComicFit", FitComic);
            Button("ComicRotate", delegate {
                if (comic == null) return;
                var menu = new ContextMenu { PlacementTarget = Get<Button>("ComicRotate"), Placement = PlacementMode.Bottom };
                AddRotationItems(menu, comicPage);
                menu.IsOpen = true;
            });
            comicPaper.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs e) {
                if (comicArtwork == null || e.Delta == 0) return;
                ZoomComicAt(e.GetPosition(comicPaper), e.Delta);
                e.Handled = true;
            };
            comicPaper.MouseRightButtonUp += delegate(object sender, MouseButtonEventArgs e) {
                if (comic == null) return;
                SelectComicAt(e.GetPosition(comicPaper));
                OpenPairMenu(comicPaper, PlacementMode.MousePoint, true);
                e.Handled = true;
            };
            comicPaper.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                if (comicView.IsIdentity || comicArtwork == null) return;
                comicPaper.Focus();
                if (!comicPaper.CaptureMouse()) return;
                comicPanning = true;
                comicPanMoved = false;
                comicPanStart = comicPanPrevious = e.GetPosition(comicPaper);
                e.Handled = true;
            };
            comicPaper.PreviewMouseMove += delegate(object sender, MouseEventArgs e) {
                if (!comicPanning) return;
                Point point = e.GetPosition(comicPaper);
                Vector travel = point - comicPanStart;
                comicPanMoved = comicPanMoved || Math.Abs(travel.X) >= SystemParameters.MinimumHorizontalDragDistance ||
                    Math.Abs(travel.Y) >= SystemParameters.MinimumVerticalDragDistance;
                if (comicPanMoved)
                {
                    PanComic(point - comicPanPrevious);
                    comicPanPrevious = point;
                }
                e.Handled = true;
            };
            comicPaper.PreviewMouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e) {
                if (!comicPanning) return;
                if (!comicPanMoved) SelectComicAt(e.GetPosition(comicPaper));
                comicPaper.ReleaseMouseCapture();
                e.Handled = true;
            };
            comicPaper.LostMouseCapture += delegate { comicPanning = false; };
        }

        void ZoomComicAt(Point anchorPoint, int delta)
        {
            if (comicArtwork == null) return;
            double current = comicView.M11;
            double target = Math.Min(6, Math.Max(1, current * Math.Pow(1.2, delta / 120.0)));
            if (target <= 1.000001) { FitComic(); return; }
            if (Math.Abs(target - current) < .000001) return;
            comicPaper.Reset();
            comicView.ScaleAt(target / current, target / current, anchorPoint.X, anchorPoint.Y);
            UpdateComicZoom();
            RenderComicView();
        }
        void PanComic(Vector offset)
        {
            Rect art = Rect.Transform(comicArtwork.Bounds, comicView);
            if (art.IsEmpty) return;
            double visibleX = Math.Min(64, art.Width / 2), visibleY = Math.Min(64, art.Height / 2);
            double x = Math.Max(visibleX - art.Right, Math.Min(offset.X, comicPaper.ActualWidth - visibleX - art.Left));
            double y = Math.Max(visibleY - art.Bottom, Math.Min(offset.Y, comicPaper.ActualHeight - visibleY - art.Top));
            comicView.Translate(x, y);
            RenderComicView();
        }
        void FitComic()
        {
            if (comicView.IsIdentity) return;
            comicPaper.Reset();
            ResetComicView();
            RenderComicView();
        }
        void ResetComicView()
        {
            comicView = Matrix.Identity;
            UpdateComicZoom();
        }
        void UpdateComicZoom()
        {
            Get<Button>("ComicFit").Content = Math.Round(comicView.M11 * 100) + "%";
            comicPaper.AllowPageDrag = comicView.IsIdentity;
            comicPaper.Cursor = comicView.IsIdentity ? null : Cursors.Hand;
        }
        void RenderComicView()
        {
            if (comicArtwork == null || comicView.IsIdentity) comicPaper.Page = comicArtwork;
            else
            {
                var zoomed = new DrawingGroup { Transform = new MatrixTransform(comicView) };
                zoomed.Children.Add(comicArtwork);
                zoomed.Freeze();
                comicPaper.Page = zoomed;
            }
            comicPaper.InvalidateVisual();
        }
        void TurnComic(int sign)
        {
            if (comicLayout == null || !InRange(comicLayout.SpreadAt(comicPage) + LogicalDirection(sign))) return;
            FitComic();
            comicPaper.Turn(sign);
        }

        int ComicAngle(int page)
        {
            int turns;
            return comicRotations.TryGetValue(page, out turns) ? turns * 90 : 0;
        }
        static Size OrientedSize(BitmapSource image, int angle)
        {
            return angle % 180 == 0 ? new Size(image.PixelWidth, image.PixelHeight) : new Size(image.PixelHeight, image.PixelWidth);
        }
        void AddRotationItems(ContextMenu menu, int page)
        {
            menu.Items.Add(new MenuItem { Header = "第 " + (page + 1) + " 页", IsEnabled = false });
            AddRotationItem(menu, page, "逆时针旋转 90°", (ComicAngle(page) / 90 + 3) % 4);
            AddRotationItem(menu, page, "顺时针旋转 90°", (ComicAngle(page) / 90 + 1) % 4);
            AddRotationItem(menu, page, "恢复原始方向", 0).IsEnabled = ComicAngle(page) != 0;
        }
        MenuItem AddRotationItem(ContextMenu menu, int page, string label, int turns)
        {
            var item = new MenuItem { Header = label };
            var source = comic;
            item.Click += delegate { if (comic == source) RotateComicPage(page, turns); };
            menu.Items.Add(item);
            return item;
        }
        void RotateComicPage(int page, int turns)
        {
            if (turns == 0) comicRotations.Remove(page);
            else comicRotations[page] = turns;
            thumbnails[page].Rotate(turns * 90);
            SetComicPage(page);
            SaveComic();
        }
    }
}
