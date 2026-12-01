using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Media;

namespace Shujian
{
    public sealed partial class ReaderWindow
    {
        bool fullScreen;
        Rect boundsBeforeFullScreen;
        WindowState stateBeforeFullScreen;
        WindowStyle styleBeforeFullScreen;
        ResizeMode resizeBeforeFullScreen;
        Size minimumBeforeFullScreen;

        Rect SavedWindowBounds { get { return fullScreen ? boundsBeforeFullScreen : Window.RestoreBounds; } }
        WindowState SavedWindowState { get { return fullScreen ? stateBeforeFullScreen : Window.WindowState; } }

        void SetWindowFullScreen(bool enable)
        {
            if (fullScreen == enable) return;
            if (enable)
            {
                var handle = new WindowInteropHelper(Window).EnsureHandle();
                var screen = Screen.FromHandle(handle).Bounds;
                var dpi = VisualTreeHelper.GetDpi(Window);
                var bounds = new Rect(screen.Left, screen.Top, screen.Width, screen.Height);
                bounds.Scale(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY);

                boundsBeforeFullScreen = Window.RestoreBounds;
                if (boundsBeforeFullScreen.IsEmpty)
                    boundsBeforeFullScreen = new Rect(Window.Left, Window.Top, Window.Width, Window.Height);
                stateBeforeFullScreen = Window.WindowState;
                styleBeforeFullScreen = Window.WindowStyle;
                resizeBeforeFullScreen = Window.ResizeMode;
                minimumBeforeFullScreen = new Size(Window.MinWidth, Window.MinHeight);
                fullScreen = true;

                Window.WindowState = WindowState.Normal;
                Window.WindowStyle = WindowStyle.None;
                Window.ResizeMode = ResizeMode.NoResize;
                Window.MinWidth = 0;
                Window.MinHeight = 0;
                SetWindowBounds(bounds);
            }
            else
            {
                Window.WindowStyle = styleBeforeFullScreen;
                Window.ResizeMode = resizeBeforeFullScreen;
                Window.MinWidth = minimumBeforeFullScreen.Width;
                Window.MinHeight = minimumBeforeFullScreen.Height;
                SetWindowBounds(boundsBeforeFullScreen);
                Window.WindowState = stateBeforeFullScreen;
                fullScreen = false;
            }
        }

        void SetWindowBounds(Rect bounds)
        {
            Window.Left = bounds.Left;
            Window.Top = bounds.Top;
            Window.Width = bounds.Width;
            Window.Height = bounds.Height;
        }
    }
}
