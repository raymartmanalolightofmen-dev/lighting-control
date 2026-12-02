using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LightingControl.Engine;

namespace LightingControl.App;

/// <summary>Draws the stage preview: trusses, fixtures, glow and moving-head beams.</summary>
public sealed class StageView : FrameworkElement
{
    private static readonly Brush Floor = Freeze(new LinearGradientBrush(Color.FromRgb(0x0D, 0x10, 0x17), Color.FromRgb(0x09, 0x0B, 0x10), 90));
    private static readonly Pen Truss = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0x1F, 0x25, 0x33))), 3));
    private static readonly Brush Body = Freeze(new SolidColorBrush(Color.FromRgb(0x1B, 0x20, 0x30)));
    private static readonly Pen BodyPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0x39, 0x41, 0x5A))), 1.5));
    private static readonly Pen SelectPen = Freeze(new Pen(Brushes.White, 2) { DashStyle = DashStyles.Dash });
    private static readonly Brush LabelBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x8B, 0x93, 0xA7)));
    private static readonly Typeface LabelFace = new("Segoe UI");

    public const string LibraryFormat = "LightingControl.LibraryItem";
    private static readonly Pen GridPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF))), 1));

    private StateSnapshot? _state;
    private Point? _dragLast;
    private bool _dropHover;
    private IReadOnlySet<int> _selected = new HashSet<int>();

    /// <summary>Raised on click: fixture id (or null for empty space) and whether Ctrl was held.</summary>
    public event Action<int?, bool>? FixtureClicked;

    /// <summary>Design mode: selected fixtures were dragged by (dx, dy) as fractions of the stage size.</summary>
    public event Action<double, double>? FixturesDragged;

    /// <summary>Design mode: a library item (key) was dropped at (x, y), 0..1.</summary>
    public event Action<string, double, double>? LibraryDropped;

    private bool _designMode;

    /// <summary>When on, fixtures can be dragged around and library items dropped onto the stage.</summary>
    public bool DesignMode
    {
        get => _designMode;
        set
        {
            _designMode = value;
            AllowDrop = value;
            InvalidateVisual();
        }
    }

    public StageView()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    public void Update(StateSnapshot state, IReadOnlySet<int> selected)
    {
        _state = state;
        _selected = selected;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Floor, null, new Rect(0, 0, w, h));
        if (DesignMode)
        {
            for (int i = 1; i < 20; i++)
            {
                dc.DrawLine(GridPen, new Point(w * i / 20, 0), new Point(w * i / 20, h));
                dc.DrawLine(GridPen, new Point(0, h * i / 20), new Point(w, h * i / 20));
            }
            if (_dropHover) dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(0x5B, 0x8C, 0xFF)), 3), new Rect(1.5, 1.5, w - 3, h - 3));
        }
        else
        {
            foreach (double y in new[] { 0.2, 0.52, 0.78 })
                dc.DrawLine(Truss, new Point(w * 0.05, h * y), new Point(w * 0.95, h * y));
        }
        if (_state is null) return;

        double scale = Math.Clamp(w / 900, 0.55, 1.2);

        // Beams from moving heads
        foreach (var f in _state.Fixtures)
        {
            if (!f.HasPosition || Brightness(f.Output) < 0.01) continue;
            var from = new Point(f.X * w, f.Y * h);
            var to = new Point((f.X + (f.LivePan - 0.5) * 0.9) * w, (0.95 + (f.LiveTilt - 0.5) * 0.2) * h);
            double spread = 26 * scale;
            var beam = new StreamGeometry();
            using (var g = beam.Open())
            {
                g.BeginFigure(new Point(from.X - 4, from.Y), true, true);
                g.LineTo(new Point(to.X - spread, to.Y), false, false);
                g.LineTo(new Point(to.X + spread, to.Y), false, false);
                g.LineTo(new Point(from.X + 4, from.Y), false, false);
            }
            var brush = new LinearGradientBrush(ToColor(f.Output, 0.55), ToColor(f.Output, 0.02), new Point(0.5, 0), new Point(0.5, 1));
            dc.DrawGeometry(brush, null, beam);
        }

        // Glow
        foreach (var f in _state.Fixtures)
        {
            double b = Brightness(f.Output);
            if (b < 0.01) continue;
            double r = Size(f, scale) * 3.2;
            var glow = new RadialGradientBrush(ToColor(f.Output, 0.5), ToColor(f.Output, 0));
            dc.DrawEllipse(glow, null, new Point(f.X * w, f.Y * h), r, r);
        }

        // Bodies, colour and selection
        foreach (var f in _state.Fixtures)
        {
            var c = new Point(f.X * w, f.Y * h);
            double s = Size(f, scale);
            var fill = new SolidColorBrush(ToColor(f.Output, Math.Min(1, 0.15 + Brightness(f.Output))));
            if (f.Kind == "pixel")
            {
                dc.DrawRoundedRectangle(Body, BodyPen, new Rect(c.X - s, c.Y - s, s * 2, s * 2), 3, 3);
                dc.DrawRoundedRectangle(fill, null, new Rect(c.X - s + 2, c.Y - s + 2, s * 2 - 4, s * 2 - 4), 2, 2);
            }
            else
            {
                dc.DrawEllipse(Body, BodyPen, c, s, s);
                dc.DrawEllipse(fill, null, c, s - 3, s - 3);
            }
            if (_selected.Contains(f.Id))
            {
                if (f.Kind == "pixel") dc.DrawRectangle(null, SelectPen, new Rect(c.X - s - 4, c.Y - s - 4, s * 2 + 8, s * 2 + 8));
                else dc.DrawEllipse(null, SelectPen, c, s + 5, s + 5);
            }
            if (DesignMode)
            {
                var label = new FormattedText($"{f.Name}  {f.Universe}.{f.Channel}", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    LabelFace, 10, LabelBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                if (f.Kind != "pixel" || _selected.Contains(f.Id))
                    dc.DrawText(label, new Point(c.X - label.Width / 2, c.Y + s + 4));
            }
            else if (f.Kind != "pixel" && w > 500)
            {
                var text = new FormattedText(f.Name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelFace, 11, LabelBrush,
                    VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(text, new Point(c.X - text.Width / 2, c.Y + s + 4));
            }
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (_state is null) return;
        var p = e.GetPosition(this);
        double scale = Math.Clamp(ActualWidth / 900, 0.55, 1.2);
        FixtureState? best = null;
        double bestD = double.MaxValue;
        foreach (var f in _state.Fixtures)
        {
            double d = Math.Sqrt(Math.Pow(f.X * ActualWidth - p.X, 2) + Math.Pow(f.Y * ActualHeight - p.Y, 2));
            if (d < bestD)
            {
                bestD = d;
                best = f;
            }
        }
        bool additive = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        int? hit = best is not null && bestD <= Size(best, scale) + 12 ? best.Id : null;
        FixtureClicked?.Invoke(hit, additive);
        if (DesignMode && hit is not null && !additive)
        {
            _dragLast = p;
            CaptureMouse();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragLast is not { } last || e.LeftButton != MouseButtonState.Pressed || ActualWidth <= 0 || ActualHeight <= 0) return;
        var p = e.GetPosition(this);
        FixturesDragged?.Invoke((p.X - last.X) / ActualWidth, (p.Y - last.Y) / ActualHeight);
        _dragLast = p;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        _dragLast = null;
        ReleaseMouseCapture();
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        e.Effects = DesignMode && e.Data.GetDataPresent(LibraryFormat) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        _dropHover = DesignMode && e.Data.GetDataPresent(LibraryFormat);
        InvalidateVisual();
    }

    protected override void OnDragLeave(DragEventArgs e)
    {
        base.OnDragLeave(e);
        _dropHover = false;
        InvalidateVisual();
    }

    protected override void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        _dropHover = false;
        if (!DesignMode || e.Data.GetData(LibraryFormat) is not string key || ActualWidth <= 0 || ActualHeight <= 0) return;
        var p = e.GetPosition(this);
        LibraryDropped?.Invoke(key, p.X / ActualWidth, p.Y / ActualHeight);
        e.Handled = true;
    }

    private static double Size(FixtureState f, double scale) =>
        (f.Kind == "pixel" ? 7 : f.Kind == "moving-head" ? 13 : 15) * scale;

    private static double Brightness(ColorState c) => Math.Max(c.R, Math.Max(c.G, c.B));

    private static Color ToColor(ColorState c, double alpha) =>
        Color.FromArgb((byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255), (byte)Math.Round(c.R * 255), (byte)Math.Round(c.G * 255), (byte)Math.Round(c.B * 255));

    private static T Freeze<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }
}
