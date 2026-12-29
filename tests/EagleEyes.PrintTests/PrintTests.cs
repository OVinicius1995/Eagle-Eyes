using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using System.IO;
using System.Text.Json;
using EagleEyes.App;
class PrintTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }
    static int[] Read(BitmapSource image)
    {
        var result = new int[image.PixelWidth*image.PixelHeight];
        image.CopyPixels(result, image.PixelWidth*4, 0);
        return result;
    }
    [STAThread]
    static void Main()
    {
        try { Run(); }
        catch (Exception e) { Console.Error.WriteLine(e); Environment.ExitCode=1; }
    }
    static void Run()
    {
        var settings = JsonSerializer.Deserialize<Settings>("{\"FullMonitor\":true}")!;
        Check(!settings.SelectPrintArea, "Legacy default");
        settings.SelectPrintArea = true;
        var saved = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(settings))!;
        Check(saved.SelectPrintArea && saved.FullMonitor, "Independent settings");
        const int w = 920, h = 560;
        var pixels = Enumerable.Repeat(unchecked((int)0xffe7eff9), w*h).ToArray();
        pixels[80*w+180]=unchecked((int)0xff123456);
        var image = BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
        image.Freeze();
        var bounds = Native.Rectangle(-920, -70, w, h);
        var monitor = new Native.Monitor("test",bounds,bounds);
        var completed = 0;
        BitmapSource? output = null;
        var window = new PrintSelection(monitor, image, result => { completed++; output = result; });
        var root = (Grid)window.Content;
        var overlay = (Canvas)root.Children[1];
        var canvas = (Canvas)((Viewbox)root.Children[0]).Child;
        var surface = (PrintCanvas)canvas.Children[0];
        void Layout(double scale = 1)
        {
            root.Measure(new Size(w/scale,h/scale));
            root.Arrange(new Rect(0,0,w/scale,h/scale));
            root.UpdateLayout();
        }
        void Click(string name)
        {
            var button = overlay.Children.OfType<Border>().Select(b => (Panel)b.Child)
                .SelectMany(p => p.Children.OfType<Button>()).Single(b => AutomationProperties.GetName(b) == name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Layout();
        window.HandleKey(Key.C,ModifierKeys.Control);
        Check(completed==0, "Ctrl+C before selection ignored");
        surface.Begin(new Point(720,415));
        surface.End(new Point(180,80));
        Layout();
        Check(completed==0 && surface.Area==new Rect(180,80,540,335), "Reverse drag stays open");
        var original = Read(surface.Export());
        Check(original[0]==pixels[80*w+180] && original.Length==540*335, "Exact source crop");
        foreach (var tool in new[]{ PrintTool.Line, PrintTool.Arrow, PrintTool.Rectangle, PrintTool.Ellipse, PrintTool.Pen, PrintTool.Marker, PrintTool.Text })
        {
            surface.Tool = tool;
            if(tool==PrintTool.Text) surface.AddText(new Point(220,150),"Texto");
            else
            {
                surface.Begin(new Point(220,150));
                surface.Update(new Point(310,200));
                surface.End(new Point(460,300));
            }
            var result=Read(surface.Export());
            Check(!original.SequenceEqual(result) && result[0]==original[0] && result[^1]==original[^1],tool+" renders without chrome");
            window.HandleKey(Key.Z,ModifierKeys.Control);
            Check(original.SequenceEqual(Read(surface.Export())),tool+" undo");
        }
        surface.Tool = PrintTool.Move;
        surface.Begin(new Point(180,80)); surface.End(new Point(170,70));
        surface.Begin(new Point(400,200)); surface.End(new Point(410,210));
        Check(surface.Area==new Rect(180,80,550,345), "Resize and move");
        Click("Vermelho"); Click("Retângulo");
        surface.Begin(new Point(250,150)); surface.End(new Point(510,280));
        Click("Azul"); Click("Seta");
        surface.Begin(new Point(640,310)); surface.End(new Point(504,215));
        Click("Texto"); surface.Begin(new Point(286,189));
        var input=canvas.Children.OfType<TextBox>().Single();
        Layout();
        double emptyWidth=input.ActualWidth;
        Check(emptyWidth>0 && emptyWidth<=40 && input.ActualHeight<=26, "Compact initial size");
        input.Text="Revisar aqui";
        Layout();
        double shortWidth=input.ActualWidth;
        Check(shortWidth>emptyWidth && shortWidth<140 && input.ActualHeight<27, "Fits short text");
        input.Text=string.Concat(Enumerable.Repeat("Revisar aqui ", 10));
        Layout();
        Check(input.ActualHeight>30 && input.ActualWidth+Canvas.GetLeft(input)<=surface.Area.Right, "Wrap within selection");
        input.Text="Revisar aqui";
        Layout();
        Check(input.ActualWidth==shortWidth, "Shrinks after deletion");
        if (Environment.GetEnvironmentVariable("PRINT_PROOF")=="1")
        {
            var proof = new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
            proof.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(proof));
            using var stream = File.Create("typing-proof.png");
            encoder.Save(stream);
        }
        Click("Lápis");
        Layout();
        if (Environment.GetEnvironmentVariable("PRINT_PROOF")=="1")
        {
            var proof = new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
            proof.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(proof));
            using var stream = File.Create("editor-proof.png");
            encoder.Save(stream);
        }
        Check(completed==0, "Tools do not save");
        window.HandleKey(Key.Tab,ModifierKeys.None);
        Check(overlay.Children.OfType<Border>().All(b=>b.Visibility==Visibility.Collapsed), "Tab hides tools");
        window.HandleKey(Key.Tab,ModifierKeys.None);
        window.HandleKey(Key.C,ModifierKeys.Control);
        Check(completed==1 && output!=null && output.IsFrozen && output.PixelWidth==550 && output.PixelHeight==345, "Confirm returns frozen selected image");
        var exported=Read(output!);
        Check(exported.Contains(unchecked((int)0xffff0000)) && exported.Contains(unchecked((int)0xff00bfff)), "Selected colors in export");
        var target = Directory.CreateTempSubdirectory("EaglePrintTests").FullName;
        Screenshot.Save(output!,target);
        string png = Directory.GetFiles(target, "*.png").Single();
        using (var stream = File.OpenRead(png))
        {
            var decoded = BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            Check(Read(new FormatConvertedBitmap(decoded, PixelFormats.Bgra32,null,0)).SequenceEqual(exported),"PNG pixels match Ctrl+C result");
        }
        File.Delete(png);
        Directory.Delete(target);
        surface.SelectAll();
        Layout(1.5);
        Check(overlay.Children.OfType<Border>().All(b=> Canvas.GetLeft(b)>=0 && Canvas.GetTop(b)>=0 &&
            Canvas.GetLeft(b)+b.ActualWidth <= w/1.5 + 1 && Canvas.GetTop(b)+b.ActualHeight <= h/1.5 + 1), "Full screen bars at 150%");
        Click("Texto");
        surface.Begin(new Point(w-12,h-16));
        var edge=canvas.Children.OfType<TextBox>().Single();
        edge.Text="Oi";
        Layout(1.5);
        Check(edge.ActualWidth <= 55 && Canvas.GetLeft(edge)+edge.ActualWidth <= w && Canvas.GetTop(edge)+edge.ActualHeight<=h, "Compact field inside bottom-right corner at 150%");
        window.HandleKey(Key.Escape,ModifierKeys.None);
        Check(completed==2 && output==null, "Cancel yields no image");
    }
}
