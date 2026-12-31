using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PUBGRangeHUD.Core;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace PUBGRangeHUD.App;

public partial class RegionCalibratorWindow : Window
{
    private Point _start;
    private bool _dragging;

    public NormalizedRect? SelectedNormalizedRect { get; private set; }

    public RegionCalibratorWindow(string title, int monitorIndex)
    {
        InitializeComponent();
        TxtTitle.Text = title;

        var screen = ScreenCapture.GetScreen(monitorIndex);
        // Convert physical pixel bounds to WPF DIPs via SourceInitialized or fallback scaling
        Left = screen.Bounds.Left;
        Top = screen.Bounds.Top;
        Width = screen.Bounds.Width;
        Height = screen.Bounds.Height;
        Loaded += (_, _) =>
        {
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget is not null)
            {
                var m = src.CompositionTarget.TransformFromDevice;
                var tl = m.Transform(new Point(screen.Bounds.Left, screen.Bounds.Top));
                var br = m.Transform(new Point(screen.Bounds.Right, screen.Bounds.Bottom));
                Left = tl.X;
                Top = tl.Y;
                Width = br.X - tl.X;
                Height = br.Y - tl.Y;
            }
        };
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
        }
    }

    private void Canvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _start = e.GetPosition(DrawCanvas);
        _dragging = true;
        SelectionRect.Visibility = Visibility.Visible;
        Canvas.SetLeft(SelectionRect, _start.X);
        Canvas.SetTop(SelectionRect, _start.Y);
        SelectionRect.Width = 0;
        SelectionRect.Height = 0;
        DrawCanvas.CaptureMouse();
    }

    private void Canvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        var cur = e.GetPosition(DrawCanvas);
        double x = Math.Min(_start.X, cur.X);
        double y = Math.Min(_start.Y, cur.Y);
        double w = Math.Abs(cur.X - _start.X);
        double h = Math.Abs(cur.Y - _start.Y);
        Canvas.SetLeft(SelectionRect, x);
        Canvas.SetTop(SelectionRect, y);
        SelectionRect.Width = w;
        SelectionRect.Height = h;
        TxtCoords.Text = $"区域：{(int)w} × {(int)h} px（相对屏宽 {w / Math.Max(1, ActualWidth):P1}）";
    }

    private void Canvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        DrawCanvas.ReleaseMouseCapture();

        double x = Canvas.GetLeft(SelectionRect);
        double y = Canvas.GetTop(SelectionRect);
        double w = SelectionRect.Width;
        double h = SelectionRect.Height;
        if (w >= 40 && h >= 40 && ActualWidth > 0 && ActualHeight > 0)
        {
            SelectedNormalizedRect = new NormalizedRect(
                Math.Clamp(x / ActualWidth, 0, 1),
                Math.Clamp(y / ActualHeight, 0, 1),
                Math.Clamp(w / ActualWidth, 0.05, 1),
                Math.Clamp(h / ActualHeight, 0.05, 1));
            DialogResult = true;
        }
        else
        {
            DialogResult = false;
        }
        Close();
    }
}
