using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Shujian
{
    public sealed class PaperSurface : FrameworkElement
    {
        public Func<int, DrawingGroup> Preview;
        public Action<int> Commit;
        public DrawingGroup Page;
        public Color Paper = Color.FromRgb(251, 248, 239);
        public bool Animated = true;
        public Rect BookBounds = Rect.Empty;
        public Func<int, bool> TurnLeaf;
        public Action<Point> SelectPage;
        public bool AllowPageDrag = true;
        DrawingGroup adjacent;
        int direction;
        bool upper, dragged, half;
        Point origin, finger;
        DispatcherTimer timer;
        public PaperSurface() { ClipToBounds = true; Focusable = true; }
        public void Reset()
        {
            if (timer != null) { timer.Stop(); timer = null; }
            direction = 0; adjacent = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            InvalidateVisual();
        }
        public void Turn(int sign)
        {
            if (direction != 0 || Page == null) return;
            if (!Begin(sign, false)) return;
            if (!Animated) Finish(true);
            else Animate(true);
        }
        bool Begin(int sign, bool fromTop)
        {
            if (Preview == null) return false;
            adjacent = Preview(sign);
            if (adjacent == null) return false;
            direction = sign; upper = fromTop;
            half = TurnLeaf != null && TurnLeaf(sign);
            finger = Corner;
            return true;
        }
        Rect Sheet { get { return BookBounds.IsEmpty ? new Rect(RenderSize) : BookBounds; } }
        Point Corner { get { var r = Sheet; return new Point(direction > 0 ? r.Right : r.Left, upper ? r.Top : r.Bottom); } }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e); Focus();
            var position = e.GetPosition(this);
            if (BeginDrag(position)) { CaptureMouse(); e.Handled = true; }
            else if (direction == 0 && SelectPage != null) SelectPage(position);
        }
        public bool BeginDrag(Point position)
        {
            if (!AllowPageDrag || direction != 0 || Page == null) return false;
            origin = position;
            var sheet = Sheet;
            double edge = Math.Min(125, sheet.Width * (SelectPage == null ? .20 : .13));
            if (!BookBounds.IsEmpty && (origin.Y < sheet.Top || origin.Y > sheet.Bottom)) return false;
            int sign = origin.X <= sheet.Left + edge ? -1 : origin.X >= sheet.Right - edge ? 1 : 0;
            if (sign == 0 || !Begin(sign, origin.Y < sheet.Top + sheet.Height / 2)) return false;
            dragged = false; return true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (IsMouseCaptured) DragTo(e.GetPosition(this));
        }
        public void DragTo(Point p)
        {
            if (direction == 0 || timer != null) return;
            if ((p - origin).Length > SystemParameters.MinimumHorizontalDragDistance) dragged = true;
            double pull = Math.Max(0, (origin.X - p.X) * direction);
            if (half) pull = Math.Min(pull, Sheet.Width);
            double lift = Math.Min(Sheet.Height * .46, Math.Abs(p.Y - origin.Y) + Math.Min(45, pull * .20));
            finger = new Point(Corner.X - direction * pull, Corner.Y + (upper ? lift : -lift));
            InvalidateVisual();
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!IsMouseCaptured || direction == 0) return;
            EndDrag(e.GetPosition(this));
            if (IsMouseCaptured) ReleaseMouseCapture();
            e.Handled = true;
        }
        public void EndDrag(Point p)
        {
            if (direction == 0 || timer != null) return;
            bool complete = !dragged || (origin.X - p.X) * direction > Sheet.Width * .23;
            if (Animated) Animate(complete); else Finish(complete);
        }
        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (direction != 0 && timer == null) Reset();
        }
        void Animate(bool complete)
        {
            var c = Corner; var from = finger;
            var to = complete ? new Point(c.X - direction * (half ? Sheet.Width : 2 * Sheet.Width + 4), c.Y) : c;
            var clock = Stopwatch.StartNew();
            timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
            timer.Tick += delegate {
                double t = Math.Min(1, clock.Elapsed.TotalMilliseconds / (complete ? 360 : 210));
                double v = t * t * (3 - 2 * t);
                finger = new Point(from.X + (to.X - from.X) * v, from.Y + (to.Y - from.Y) * v + (upper ? 1 : -1) * 34 * Math.Sin(Math.PI * t));
                InvalidateVisual();
                if (t >= 1) Finish(complete);
            };
            timer.Start();
        }
        void Finish(bool complete)
        {
            int sign = direction;
            Reset();
            if (complete && Commit != null) Commit(sign);
        }
        protected override void OnRender(DrawingContext dc)
        {
            var bounds = new Rect(RenderSize);
            var paper = new SolidColorBrush(Paper);
            dc.DrawRectangle(paper, null, bounds);
            if (Page == null) return;
            if (!Animated || direction == 0 || adjacent == null || (Corner - finger).Length < 1) { dc.DrawDrawing(Page); return; }
            var sheet = Sheet;
            double spine = sheet.X + sheet.Width / 2;
            var moving = half ? new Rect(direction > 0 ? spine : sheet.Left, sheet.Top, sheet.Width / 2, sheet.Height) : sheet;
            dc.DrawDrawing(Page);
            dc.PushClip(new RectangleGeometry(moving)); dc.DrawRectangle(paper, null, moving); dc.DrawDrawing(adjacent); dc.Pop();
            var corners = new[] { moving.TopLeft, moving.TopRight, moving.BottomRight, moving.BottomLeft };
            Point corner = Corner;
            Vector n = corner - finger; n.Normalize();
            Point middle = finger + (corner - finger) * .5;
            Geometry still = ClipHalf(corners, middle, n, false);
            dc.PushClip(still); dc.DrawRectangle(paper, null, bounds); dc.DrawDrawing(Page); dc.Pop();
            Geometry fold = ClipHalf(corners, middle, n, true);
            double dot = middle.X * n.X + middle.Y * n.Y;
            var mirror = new MatrixTransform(1 - 2*n.X*n.X, -2*n.X*n.Y, -2*n.X*n.Y, 1 - 2*n.Y*n.Y, 2*dot*n.X, 2*dot*n.Y);
            var back = fold.Clone(); back.Transform = mirror;
            dc.PushTransform(new TranslateTransform(-direction * 5, 3));
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(42, 24, 24, 24)), null, back); dc.Pop();
            dc.PushClip(back);
            dc.DrawRectangle(paper, null, bounds);
            dc.PushTransform(mirror);
            if (half)
            {
                dc.PushTransform(new MatrixTransform(-1, 0, 0, 1, spine * 2, 0));
                dc.DrawDrawing(adjacent);
                dc.Pop();
            }
            else
            {
                dc.PushOpacity(.075); dc.DrawDrawing(Page); dc.Pop();
            }
            dc.Pop();
            var shade = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = middle, EndPoint = middle - n * 58 };
            shade.GradientStops.Add(new GradientStop(Color.FromArgb(96, 52, 47, 42), 0));
            shade.GradientStops.Add(new GradientStop(Color.FromArgb(72, 255, 253, 245), .42));
            shade.GradientStops.Add(new GradientStop(Color.FromArgb(23, 65, 60, 54), 1));
            dc.DrawRectangle(shade, null, bounds); dc.Pop();
        }
        static Geometry ClipHalf(Point[] polygon, Point mid, Vector normal, bool positive)
        {
            var points = new List<Point>();
            for (int i = 0; i < polygon.Length; i++)
            {
                Point a = polygon[i], b = polygon[(i + 1) % polygon.Length];
                double da = (a - mid) * normal, db = (b - mid) * normal;
                bool insideA = positive ? da >= 0 : da <= 0, insideB = positive ? db >= 0 : db <= 0;
                if (insideA) points.Add(a);
                if (insideA != insideB) points.Add(a + (b - a) * (da / (da - db)));
            }
            var g = new StreamGeometry();
            if (points.Count > 2) using (var ctx = g.Open()) { ctx.BeginFigure(points[0], true, true); ctx.PolyLineTo(points.GetRange(1, points.Count - 1), true, false); }
            return g;
        }
    }
}
