using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Aquitera.GameBooster.UI.ViewModels;

namespace Aquitera.GameBooster.UI;

/// <summary>
/// UI smoke test: "AquiteraGameBooster.exe --ui-snapshot &lt;folder&gt;" visits every page with real data,
/// renders each one to PNG, records WPF binding errors to bindings.log, then exits.
/// It never applies or restores an optimization.
/// </summary>
internal static class UiSnapshot
{
    public static string? GetFolder(string[] args)
    {
        var i = Array.IndexOf(args, "--ui-snapshot");
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    public static void InstallBindingErrorLog(string folder)
    {
        Directory.CreateDirectory(folder);
        var listener = new TextWriterTraceListener(Path.Combine(folder, "bindings.log"));
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        Trace.AutoFlush = true;
    }

    public static async Task RunAsync(Window window, MainViewModel vm, string folder)
    {
        await Task.Delay(1500);
        var index = 1;
        foreach (var page in vm.Pages)
        {
            vm.Current = page;
            // Give background work (WMI, counters, scans) time to finish.
            for (var waited = 0; waited < 15000 && (page.IsBusy || waited < 3000); waited += 250)
                await Task.Delay(250);
            Save(window, Path.Combine(folder, $"{index:00}-{Slug(page.Title)}.png"));
            SaveFullScroll(window, Path.Combine(folder, $"{index++:00}-{Slug(page.Title)}-full.png"));
            LogHeadings(window, Path.Combine(folder, "visual.log"), page.Title);
        }
        // Update banner: a real GitHub check, run as if this build were 0.0.1 so the latest release shows as available.
        // Snapshot (test) runs only; normal runs compare with the real version.
        if (await vm.Updates.CheckAsIfVersionAsync(new Version(0, 0, 1)))
        {
            vm.Current = vm.Pages[0];
            await Task.Delay(2000);
            Save(window, Path.Combine(folder, $"{index:00}-update-banner.png"));
        }
        PresentationTraceSources.DataBindingSource.Flush();
        Application.Current.Shutdown(0);
    }

    private static void Save(Window window, string path)
    {
        window.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(window);
        var content = (FrameworkElement)window.Content;
        var bmp = new RenderTargetBitmap(
            (int)(content.ActualWidth * dpi.DpiScaleX), (int)(content.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        // Content has no background of its own (the Window paints it), so paint it first.
        var size = new Size(content.ActualWidth, content.ActualHeight);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, new Rect(size));
            dc.DrawRectangle(new VisualBrush(content), null, new Rect(size));
        }
        bmp.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    /// <summary>Renders the whole content of the page's main scroll area, including what is below the fold.</summary>
    private static void SaveFullScroll(Window window, string path)
    {
        System.Windows.Controls.ScrollViewer? sv = null;
        void Find(DependencyObject node)
        {
            if (sv is not null) return;
            if (node is System.Windows.Controls.ScrollViewer s && s.Content is FrameworkElement && s.ExtentHeight > s.ViewportHeight && s.ViewportHeight > 300) { sv = s; return; }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Find(VisualTreeHelper.GetChild(node, i));
        }
        Find(window);
        if (sv?.Content is not FrameworkElement content) return;

        var size = new Size(content.ActualWidth, Math.Min(content.ActualHeight, 6000));
        var dpi = VisualTreeHelper.GetDpi(window);
        var bmp = new RenderTargetBitmap((int)(size.Width * dpi.DpiScaleX), (int)(size.Height * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, new Rect(size));
            dc.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size) }, null, new Rect(size));
        }
        bmp.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    /// <summary>Logs computed colour and effective opacity of large headings, to check legibility objectively.</summary>
    private static void LogHeadings(Window window, string path, string page)
    {
        var lines = new List<string>();
        void Walk(DependencyObject node)
        {
            if (node is System.Windows.Controls.TextBlock { FontSize: >= 24 } tb)
            {
                double opacity = 1;
                for (DependencyObject? p = tb; p is not null; p = VisualTreeHelper.GetParent(p))
                    if (p is UIElement u) opacity *= u.Opacity;
                lines.Add($"{page}: \"{tb.Text}\" foreground={tb.Foreground} effectiveOpacity={opacity:0.##} effect={tb.Effect?.GetType().Name ?? "none"}");
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Walk(VisualTreeHelper.GetChild(node, i));
        }
        Walk(window);
        File.AppendAllLines(path, lines);
    }

    private static string Slug(string s) => new(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());
}
