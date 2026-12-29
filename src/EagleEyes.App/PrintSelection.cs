using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EagleEyes.Core;

namespace EagleEyes.App;

internal sealed class PrintSelection : Window
{
    readonly Native.Monitor monitor;
    readonly PrintCanvas surface;
    readonly Canvas overlay = new();
    readonly Canvas pixels;
    readonly StackPanel tools = new();
    readonly StackPanel actions = new() { Orientation = Orientation.Horizontal };
    readonly Dictionary<PrintTool, Button> toolButtons = new();
    readonly Dictionary<Brush, Button> colors = new();
    readonly Border toolBar, actionBar;
    readonly Button undo;
    readonly TextBlock size = Label("");
    readonly TextBlock help = Label("Arraste para selecionar   ·   Espaço  Monitor inteiro   ·   Tab  Ocultar ferramentas   ·   Esc  Cancelar");
    readonly Action<BitmapSource?> finish;
    TextBox? editor;
    Point textAt;
    bool hidden;
    static readonly Brush PanelBrush = new SolidColorBrush(Color.FromRgb(28, 30, 46));

    internal static async Task<BitmapSource?> EditAsync(CancellationToken cancellation)
    {
        var monitors = Native.Monitors();
        if (monitors.Count == 0) throw new InvalidOperationException("Nenhum monitor disponível para seleção.");
        // Freeze every display before any overlay becomes visible.
        var snapshots = await Task.Run(() => monitors.Select(m =>
            Screenshot.Capture(new CaptureArea(m.Bounds.Left, m.Bounds.Top, m.Bounds.Width, m.Bounds.Height))).ToArray());
        if (cancellation.IsCancellationRequested) return null;
        var result = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var windows = new List<PrintSelection>();
        void Finish(BitmapSource? image) => result.TrySetResult(image);
        using var registration = cancellation.Register(() => Finish(null));
        PrintSelection? UnderPointer()
        {
            Native.GetCursorPos(out var p);
            return windows.FirstOrDefault(w => w.IsVisible && w.monitor.Bounds.Left <= p.X && p.X < w.monitor.Bounds.Right &&
                w.monitor.Bounds.Top <= p.Y && p.Y < w.monitor.Bounds.Bottom);
        }
        try
        {
            for (int i = 0; i < monitors.Count; i++)
            {
                var window = new PrintSelection(monitors[i], snapshots[i], Finish);
                windows.Add(window);
                window.Closed += (_, _) => { windows.Remove(window); Finish(null); };
                window.surface.Changed += () =>
                {
                    if (window.surface.Dragging || window.surface.Area.IsEmpty) return;
                    foreach (var other in windows)
                        if (other != window && other.IsVisible) other.Hide();
                };
                window.PreviewKeyDown += (_, e) =>
                {
                    if (e.Handled || e.Key != Key.Space || window.editor != null || window.surface.Dragging) return;
                    e.Handled = true;
                    if (e.IsRepeat) return;
                    var target = UnderPointer() ?? window;
                    target.Activate();
                    target.surface.SelectAll();
                };
                window.Show();
            }
            (UnderPointer() ?? windows[0]).Activate();
            return await result.Task;
        }
        finally
        {
            foreach (var window in windows.ToArray()) window.Close();
        }
    }

    internal PrintSelection(Native.Monitor monitor, BitmapSource snapshot, Action<BitmapSource?> finish)
    {
        this.monitor = monitor;
        this.finish = finish;
        Title = "Eagle Eyes · Selecionar e anotar print";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        surface = new PrintCanvas(snapshot);
        pixels = new Canvas { Width = snapshot.PixelWidth, Height = snapshot.PixelHeight, ClipToBounds = true };
        pixels.Children.Add(surface);
        Content = new Grid { Children = { new Viewbox { Stretch = Stretch.Fill, Child = pixels }, overlay } };
        SourceInitialized += (_, _) => { Native.Place(this, monitor.Bounds); Native.TryExcludeFromCapture(this); };
        Loaded += (_, _) => { Native.Place(this, monitor.Bounds); PositionControls(); };
        Activated += (_, _) => { if (editor == null) Focus(); };
        PreviewKeyDown += (_, e) => e.Handled = HandleKey(e.Key, Keyboard.Modifiers);
        MouseRightButtonDown += (_, _) => finish(null);
        surface.PreviewMouseLeftButtonDown += (_, _) => { CommitText(); Activate(); };
        surface.TextRequested += StartText;

        void AddTool(PrintTool tool, string name, string path)
        {
            var button = Add(tools, ToolIcon(path), name, () => SelectTool(tool));
            toolButtons.Add(tool, button);
        }
        AddTool(PrintTool.Move, "Mover seleção", "M12,2 V22 M2,12 H22 M8,6 L12,2 16,6 M8,18 L12,22 16,18 M6,8 L2,12 6,16 M18,8 L22,12 18,16");
        AddTool(PrintTool.Pen, "Lápis", "M3,21 L5,15 17,3 21,7 9,19 Z M14,6 L18,10");
        AddTool(PrintTool.Line, "Linha", "M4,20 L20,4");
        AddTool(PrintTool.Arrow, "Seta", "M3,21 L20,4 M9,4 H20 V15");
        AddTool(PrintTool.Rectangle, "Retângulo", "M2,5 H22 V19 H2 Z");
        AddTool(PrintTool.Ellipse, "Elipse", "M2,12 A10,8 0 1 1 22,12 A10,8 0 1 1 2,12 Z");
        AddTool(PrintTool.Marker, "Marca-texto", "M5,13 L15,3 21,9 11,19 Z M6,14 L2,18 6,18 8,16 M3,22 H20");
        AddTool(PrintTool.Text, "Texto", "M4,7 V3 H20 V7 M12,3 V21 M8,21 H16");
        undo = Add(tools, ToolIcon("M9,4 L3,10 9,16 M3,10 H15 Q21,10 21,16 V20"), "Desfazer (Ctrl+Z)", surface.Undo);

        foreach (var (color, name) in new[] { (Brushes.Red, "Vermelho"), (Brushes.Gold, "Amarelo"),
            (Brushes.LimeGreen, "Verde"), (Brushes.DeepSkyBlue, "Azul"), (Brushes.MediumPurple, "Roxo"),
            (Brushes.White, "Branco"), (Brushes.Black, "Preto") })
        {
            var swatch = new System.Windows.Shapes.Ellipse { Width = 15, Height = 15, Fill = color,
                Stroke = Brushes.Gray, StrokeThickness = .7 };
            var button = Add(actions, swatch, name, () => SelectColor(color));
            button.Width = 26;
            colors.Add(color, button);
        }
        var confirm = Add(actions, "Copiar e salvar   Ctrl+C", "Copiar e salvar (Ctrl+C)", Confirm);
        confirm.Width = 148;
        confirm.Background = new SolidColorBrush(Color.FromRgb(31, 104, 77));
        confirm.FontWeight = FontWeights.SemiBold;
        Add(actions, ToolIcon("M5,5 L19,19 M19,5 L5,19"), "Cancelar (Esc)", () => finish(null));
        toolBar = Bar(tools);
        actionBar = Bar(actions);
        overlay.Children.Add(help);
        overlay.Children.Add(size);
        overlay.Children.Add(toolBar);
        overlay.Children.Add(actionBar);
        SelectColor(Brushes.Red);
        SelectTool(PrintTool.Move);
        surface.Changed += PositionControls;
        overlay.SizeChanged += (_, _) => PositionControls();
        PositionControls();
    }

    static TextBlock Label(string text) => new() { Text = text, Background = PanelBrush, Foreground = Brushes.White,
        Padding = new Thickness(8, 4, 8, 4), IsHitTestVisible = false, FontWeight = FontWeights.SemiBold };
    static Border Bar(UIElement child) => new() { Child = child, Background = PanelBrush,
        BorderBrush = Brushes.SlateGray, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
        Padding = new Thickness(4) };

    static UIElement ToolIcon(string path) => new Viewbox { Width = 20, Height = 20, Child =
        new Canvas { Width = 24, Height = 24, Children = { new System.Windows.Shapes.Path {
            Data = Geometry.Parse(path), Stroke = Brushes.White, StrokeThickness = 1.8,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round } } } };

    Button Add(Panel panel, object content, string name, Action action)
    {
        var button = new Button
        {
            Content = content, Width = 32, Height = 32, Background = Brushes.Transparent, Foreground = Brushes.White,
            BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(1), Padding = new Thickness(0),
            Cursor = Cursors.Hand, Focusable = false, ToolTip = CaptureSafeToolTip.Create(name, true)
        };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => { CommitText(); action(); };
        panel.Children.Add(button);
        return button;
    }

    void SelectTool(PrintTool tool)
    {
        surface.Tool = tool;
        foreach (var (id, button) in toolButtons)
            button.Background = id == tool ? Brushes.SlateBlue : Brushes.Transparent;
    }

    void SelectColor(Brush brush)
    {
        surface.Ink = brush;
        foreach (var (color, button) in colors)
            button.BorderBrush = color == brush ? Brushes.White : Brushes.Transparent;
        if (surface.Tool == PrintTool.Move) SelectTool(PrintTool.Pen);
    }

    void PositionControls()
    {
        double w = overlay.ActualWidth, h = overlay.ActualHeight;
        if (w <= 0 || h <= 0) return;
        double sx = w / pixels.Width, sy = h / pixels.Height;
        surface.Scale = 1 / sx;
        void Place(FrameworkElement item, double x, double y)
        {
            Canvas.SetLeft(item, Math.Clamp(x, 0, Math.Max(0, w - item.DesiredSize.Width)));
            Canvas.SetTop(item, Math.Clamp(y, 0, Math.Max(0, h - item.DesiredSize.Height)));
        }
        Rect area = surface.Area;
        bool hasArea = !area.IsEmpty && area.Width > 0 && area.Height > 0;
        bool showBars = hasArea && !surface.Dragging && !hidden;
        help.Visibility = hasArea ? Visibility.Collapsed : Visibility.Visible;
        size.Visibility = hasArea && !hidden ? Visibility.Visible : Visibility.Collapsed;
        toolBar.Visibility = actionBar.Visibility = showBars ? Visibility.Visible : Visibility.Collapsed;
        undo.IsEnabled = surface.CanUndo || editor != null;
        if (!hasArea)
        {
            help.Measure(new Size(w, h));
            Place(help, (w - help.DesiredSize.Width) / 2, 20);
            return;
        }
        size.Text = $"{area.Width} × {area.Height}";
        size.Measure(new Size(w, h));
        double x = area.Left * sx, y = area.Top * sy, right = area.Right * sx, bottom = area.Bottom * sy;
        Place(size, x, y >= size.DesiredSize.Height + 7 ? y - size.DesiredSize.Height - 7 : y + 7);
        if (!showBars) return;
        toolBar.Measure(new Size(w, h));
        actionBar.Measure(new Size(w, h));
        var a = actionBar.DesiredSize;
        var t = toolBar.DesiredSize;
        double tx = right + 8 + t.Width <= w ? right + 8 : x >= t.Width + 8 ? x - t.Width - 8 : w - t.Width - 8;
        double ay = bottom + 8 + a.Height <= h ? bottom + 8 : y >= a.Height + 8 ? y - a.Height - 8 : h - a.Height - 8;
        double ax = Math.Clamp(right - a.Width, 0, Math.Max(0, w - a.Width));
        double ty = Math.Clamp(bottom - t.Height, 0, Math.Max(0, h - t.Height));
        if (new Rect(ax, ay, a.Width, a.Height).IntersectsWith(new Rect(tx, ty, t.Width, t.Height)))
            ax = tx > w / 2 ? tx - a.Width - 8 : tx + t.Width + 8;
        Place(toolBar, tx, ty);
        Place(actionBar, ax, ay);
    }

    void StartText(Point origin)
    {
        var area = surface.Area;
        double scale = surface.Scale;
        double minWidth = Math.Min(36 * scale, area.Width);
        textAt = new Point(Math.Min(origin.X, area.Right - minWidth),
                           Math.Max(area.Y, Math.Min(origin.Y, area.Bottom - 26 * scale)));
        editor = new TextBox
        {
            FontFamily = new FontFamily("Segoe UI"), FontSize = surface.TextSize,
            Foreground = surface.Ink, CaretBrush = Brushes.White, Background = new SolidColorBrush(Color.FromArgb(120, 40, 40, 40)),
            BorderThickness = new Thickness(0), Padding = new Thickness(0), TextWrapping = TextWrapping.Wrap,
            MinWidth = minWidth, MaxWidth = area.Right - textAt.X,
            MaxHeight = area.Bottom - textAt.Y, AcceptsReturn = true
        };
        AutomationProperties.SetName(editor, "Texto da anotação");
        Canvas.SetLeft(editor, textAt.X);
        Canvas.SetTop(editor, textAt.Y);
        pixels.Children.Add(editor);
        editor.Focus();
        PositionControls();
    }

    void CommitText()
    {
        if (editor == null) return;
        var input = editor;
        editor = null;
        // Preserve the inset of the WPF text view when removing the editing background.
        input.UpdateLayout();
        var first = input.GetRectFromCharacterIndex(0);
        var inset = first.IsEmpty ? new Vector() : new Vector(first.X, Math.Max(0, first.Y));
        pixels.Children.Remove(input);
        surface.AddText(textAt + inset, input.Text, input.MaxWidth - 2 * inset.X);
        Focus();
    }

    void Confirm()
    {
        if (surface.Area.IsEmpty || surface.Dragging) return;
        CommitText();
        finish(surface.Export());
    }

    internal bool HandleKey(Key key, ModifierKeys modifiers)
    {
        bool ctrl = modifiers.HasFlag(ModifierKeys.Control);
        if (key == Key.Escape) finish(null);
        else if (ctrl && key == Key.C) Confirm();
        else if (editor != null)
        {
            if (key != Key.Enter || modifiers.HasFlag(ModifierKeys.Shift)) return false;
            CommitText();
        }
        else if (ctrl && key == Key.Z) surface.Undo();
        else if (key == Key.Tab && !surface.Area.IsEmpty) { hidden = !hidden; PositionControls(); }
        else return false;
        return true;
    }
}
