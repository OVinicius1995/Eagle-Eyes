using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EagleEyes.Core;

namespace EagleEyes.App;

internal enum PrintTool { Move, Pen, Line, Arrow, Rectangle, Ellipse, Marker, Text }

// The surrounding Viewbox maps this surface to the display. All geometry here is in source pixels.
internal sealed class PrintCanvas : FrameworkElement
{
    readonly BitmapSource snapshot;
    readonly Rect screen;
    readonly List<Drawing> marks = new();
    readonly Brush shade = new SolidColorBrush(Color.FromArgb(115, 0, 0, 0));
    readonly Pen dashed = new(Brushes.White, 1) { DashStyle = DashStyles.Dash };
    Drawing? draft;
    PolyLineSegment? stroke;
    Point anchor;
    Rect initial;
    enum Drag { None, Select, Move, Resize, Draw }
    Drag drag;
    int handle;
    internal Rect Area { get; private set; } = Rect.Empty;
    internal bool Dragging => drag != Drag.None;
    internal bool CanUndo => marks.Count != 0;
    internal PrintTool Tool { get; set; }
    internal Brush Ink { get; set; } = Brushes.Red;
    internal double Scale { get; set; } = 1;
    internal event Action? Changed;
    internal event Action<Point>? TextRequested;

    internal PrintCanvas(BitmapSource snapshot)
    {
        this.snapshot = snapshot;
        Width = snapshot.PixelWidth;
        Height = snapshot.PixelHeight;
        screen = new Rect(0, 0, Width, Height);
        Cursor = Cursors.Cross;
        MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            Begin(e.GetPosition(this));
            if (Dragging) CaptureMouse();
        };
        MouseMove += (_, e) => Update(e.GetPosition(this));
        MouseLeftButtonUp += (_, e) =>
        {
            if (!Dragging) return;
            End(e.GetPosition(this));
            ReleaseMouseCapture();
        };
        LostMouseCapture += (_, _) =>
        {
            if (!Dragging) return;
            Area = initial;
            ResetDrag();
        };
    }

    void Refresh()
    {
        InvalidateVisual();
        Changed?.Invoke();
    }

    internal void SelectAll()
    {
        if (Dragging) return;
        Area = screen;
        Refresh();
    }

    // Handle flags: left, right, top, bottom.
    static readonly int[] handles = [5, 6, 9, 10, 1, 2, 4, 8];
    Point HandlePosition(int h) => new(
        (h & 1) != 0 ? Area.Left : (h & 2) != 0 ? Area.Right : Area.Left + Area.Width / 2,
        (h & 4) != 0 ? Area.Top : (h & 8) != 0 ? Area.Bottom : Area.Top + Area.Height / 2);

    int Hit(Point p) => Area.IsEmpty ? 0 : handles.FirstOrDefault(h => (HandlePosition(h) - p).Length <= 6 * Scale);

    Point Pixel(Point p) => new(Math.Clamp(Math.Round(p.X), 0, Width), Math.Clamp(Math.Round(p.Y), 0, Height));

    internal void Begin(Point point)
    {
        if (Dragging) return;
        anchor = Pixel(point);
        initial = Area;
        handle = Hit(anchor);
        if (handle != 0) drag = Drag.Resize;
        else if (!Area.Contains(anchor)) drag = Drag.Select;
        else if (Tool == PrintTool.Move) drag = Drag.Move;
        else if (Tool == PrintTool.Text) { TextRequested?.Invoke(anchor); return; }
        else
        {
            drag = Drag.Draw;
            if (Tool is PrintTool.Pen or PrintTool.Marker)
            {
                stroke = new PolyLineSegment();
                stroke.Points.Add(anchor);
                var path = new PathGeometry([new PathFigure(anchor, [stroke], false)]);
                var drawing = new GeometryDrawing(null, MakePen(Tool == PrintTool.Marker ? 16 : 3), path);
                draft = Tool == PrintTool.Marker
                    ? new DrawingGroup { Opacity = .42, Children = { drawing } } : drawing;
            }
        }
        Refresh();
    }

    Pen MakePen(double width) => new(Ink, width * Scale)
    {
        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
    };

    internal void Update(Point point)
    {
        var p = Pixel(point);
        if (!Dragging)
        {
            Cursor = Hit(p) switch
            {
                1 or 2 => Cursors.SizeWE, 4 or 8 => Cursors.SizeNS,
                5 or 10 => Cursors.SizeNWSE, 6 or 9 => Cursors.SizeNESW,
                _ when !Area.Contains(p) => Cursors.Cross,
                _ when Tool == PrintTool.Move => Cursors.SizeAll,
                _ when Tool == PrintTool.Text => Cursors.IBeam,
                _ => Cursors.Cross
            };
            return;
        }
        switch (drag)
        {
            case Drag.Select:
                Area = new Rect(anchor, p);
                break;
            case Drag.Resize:
                Area = new Rect(
                    new Point((handle & 1) != 0 ? p.X : initial.Left, (handle & 4) != 0 ? p.Y : initial.Top),
                    new Point((handle & 2) != 0 ? p.X : initial.Right, (handle & 8) != 0 ? p.Y : initial.Bottom));
                break;
            case Drag.Move:
                Area = new Rect(Math.Clamp(initial.Left + p.X - anchor.X, 0, Width - initial.Width),
                    Math.Clamp(initial.Top + p.Y - anchor.Y, 0, Height - initial.Height), initial.Width, initial.Height);
                break;
            case Drag.Draw:
                p = new Point(Math.Clamp(p.X, Area.Left, Area.Right), Math.Clamp(p.Y, Area.Top, Area.Bottom));
                if (stroke != null)
                {
                    if (stroke.Points[^1] != p) stroke.Points.Add(p);
                }
                else draft = Shape(p);
                InvalidateVisual();
                return;
        }
        Refresh();
    }

    Drawing? Shape(Point end)
    {
        var delta = end - anchor;
        if (delta.Length < 1) return null;
        var rect = new Rect(anchor, end);
        var pen = MakePen(3);
        if (Tool == PrintTool.Arrow)
        {
            var tip = delta * Math.Min(.5, 15 * Scale / delta.Length);
            var wing = new Vector(-tip.Y, tip.X) * .45;
            var head = new PathGeometry([new PathFigure(end,
                [new LineSegment(end - tip + wing, true), new LineSegment(end - tip - wing, true)], true)]);
            return new DrawingGroup { Children = {
                new GeometryDrawing(null, pen, new LineGeometry(anchor, end - tip * .7)),
                new GeometryDrawing(Ink, null, head) } };
        }
        Geometry shape = Tool switch
        {
            PrintTool.Rectangle => new RectangleGeometry(rect),
            PrintTool.Ellipse => new EllipseGeometry(rect),
            _ => new LineGeometry(anchor, end)
        };
        return new GeometryDrawing(null, pen, shape);
    }

    internal void End(Point point)
    {
        if (!Dragging) return;
        Update(point);
        if (Area.Width < 1 || Area.Height < 1) Area = initial;
        if (draft != null) marks.Add(draft);
        ResetDrag();
    }

    void ResetDrag()
    {
        stroke = null;
        draft = null;
        drag = Drag.None;
        Refresh();
    }

    internal double TextSize => 16 * Scale;

    internal void AddText(Point origin, string value, double? wrapWidth = null)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), TextSize, Ink, 1)
            { MaxTextWidth = Math.Max(1, wrapWidth ?? (Area.Right - origin.X)) };
        var group = new DrawingGroup();
        using (var dc = group.Open()) dc.DrawText(text, origin);
        marks.Add(group);
        Refresh();
    }

    internal void Undo()
    {
        if (!CanUndo || Dragging) return;
        marks.RemoveAt(marks.Count - 1);
        Refresh();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawImage(snapshot, screen);
        if (Area.IsEmpty || Area.Width < 1 || Area.Height < 1)
        {
            dc.DrawRectangle(shade, null, screen);
            return;
        }
        var hole = new GeometryGroup { FillRule = FillRule.EvenOdd,
            Children = { new RectangleGeometry(screen), new RectangleGeometry(Area) } };
        dc.DrawGeometry(shade, null, hole);
        dc.PushClip(new RectangleGeometry(Area));
        foreach (var mark in marks) dc.DrawDrawing(mark);
        if (draft != null) dc.DrawDrawing(draft);
        dc.Pop();
        dc.DrawRectangle(null, new Pen(Brushes.Black, 1), Area);
        dc.DrawRectangle(null, dashed, Area);
        if (Dragging) return;
        foreach (int h in handles)
        {
            var p = HandlePosition(h);
            dc.DrawRectangle(Brushes.White, new Pen(Brushes.Black, 1),
                new Rect(p.X - 3 * Scale, p.Y - 3 * Scale, 6 * Scale, 6 * Scale));
        }
    }

    internal BitmapSource Export()
    {
        var region = new CaptureArea((int)Area.X, (int)Area.Y, (int)Area.Width, (int)Area.Height);
        var crop = Screenshot.Crop(snapshot, Native.Rectangle(0, 0, snapshot.PixelWidth, snapshot.PixelHeight), region);
        if (!CanUndo) return crop;
        // Composite only the crop and annotations. No selection chrome or dimming enters the PNG.
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(crop, new Rect(0, 0, region.Width, region.Height));
            dc.PushTransform(new TranslateTransform(-Area.X, -Area.Y));
            foreach (var mark in marks) dc.DrawDrawing(mark);
            dc.Pop();
        }
        var image = new RenderTargetBitmap(region.Width, region.Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }
}
