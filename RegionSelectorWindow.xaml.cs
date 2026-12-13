using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace ThaiWindowTranslator;

public partial class RegionSelectorWindow : Window
{
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_SHOWWINDOW = 0x0040;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    private bool _isDragging;
    private Point _startDip;
    private readonly Rectangle _targetWindowPhysicalBounds;
    public Rectangle SelectedPhysicalScreenRect { get; private set; } = Rectangle.Empty;

    public RegionSelectorWindow(Rectangle targetWindowPhysicalBounds)
    {
        InitializeComponent();
        _targetWindowPhysicalBounds = targetWindowPhysicalBounds;

        // Position over the target window in exact physical screen pixels (works across mixed-DPI monitors)
        SourceInitialized += (_, _) =>
        {
            if ( _targetWindowPhysicalBounds.Width > 50 && _targetWindowPhysicalBounds.Height > 50 )
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if ( hwnd != IntPtr.Zero )
                {
                    SetWindowPos(
                        hwnd,
                        HWND_TOPMOST,
                        _targetWindowPhysicalBounds.Left,
                        _targetWindowPhysicalBounds.Top,
                        _targetWindowPhysicalBounds.Width,
                        _targetWindowPhysicalBounds.Height,
                        SWP_SHOWWINDOW);
                }
            }
            else
            {
                WindowState = WindowState.Maximized;
            }
        };
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if ( e.Key == Key.Escape )
        {
            DialogResult = false;
            Close();
        }
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isDragging = true;
        _startDip = e.GetPosition(RootCanvas);
        Canvas.SetLeft(SelectionBox, _startDip.X);
        Canvas.SetTop(SelectionBox, _startDip.Y);
        SelectionBox.Width = 0;
        SelectionBox.Height = 0;
        SelectionBox.Visibility = Visibility.Visible;
        CaptureMouse();
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if ( !_isDragging ) return;

        Point curr = e.GetPosition(RootCanvas);
        double x = Math.Min(_startDip.X, curr.X);
        double y = Math.Min(_startDip.Y, curr.Y);
        double w = Math.Abs(curr.X - _startDip.X);
        double h = Math.Abs(curr.Y - _startDip.Y);

        Canvas.SetLeft(SelectionBox, x);
        Canvas.SetTop(SelectionBox, y);
        SelectionBox.Width = w;
        SelectionBox.Height = h;
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ( !_isDragging ) return;
        _isDragging = false;
        ReleaseMouseCapture();

        Point endDip = e.GetPosition(RootCanvas);
        double x = Math.Min(_startDip.X, endDip.X);
        double y = Math.Min(_startDip.Y, endDip.Y);
        double w = Math.Abs(endDip.X - _startDip.X);
        double h = Math.Abs(endDip.Y - _startDip.Y);

        if ( w < 30 || h < 20 )
        {
            DialogResult = false;
            Close();
            return;
        }

        Point screenTopLeft = RootCanvas.PointToScreen(new Point(x, y));
        Point screenBottomRight = RootCanvas.PointToScreen(new Point(x + w, y + h));

        SelectedPhysicalScreenRect = new Rectangle(
            (int)Math.Round(screenTopLeft.X),
            (int)Math.Round(screenTopLeft.Y),
            (int)Math.Round(screenBottomRight.X - screenTopLeft.X),
            (int)Math.Round(screenBottomRight.Y - screenTopLeft.Y));

        DialogResult = true;
        Close();
    }
}
