using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;

namespace InvoiceSearch.Services;

/// <summary>
/// Saves and restores window position and size across sessions.
/// </summary>
public static class WindowPlacementService
{
    private static readonly string s_placementPath;

    static WindowPlacementService()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var folder = Path.Combine(appData, "InvoiceSearch");
        Directory.CreateDirectory(folder);
        s_placementPath = Path.Combine(folder, "window-placement.json");
    }

    /// <summary>
    /// Restores window position and size from the persisted file.
    /// </summary>
    public static void Restore(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (!File.Exists(s_placementPath))
            return;

        try
        {
            var json = File.ReadAllText(s_placementPath);
            var placement = JsonSerializer.Deserialize<WindowPlacement>(json);
            if (placement is null) return;

            var (workAreas, primary) = GetWorkAreas();
            var bounds = EnsureVisible(
                new Rect(placement.Left, placement.Top, placement.Width, placement.Height),
                workAreas,
                primary);

            window.Left = bounds.Left;
            window.Top = bounds.Top;
            window.Width = bounds.Width;
            window.Height = bounds.Height;

            if (placement.IsMaximized)
                window.WindowState = WindowState.Maximized;
        }
        catch
        {
            // Ignore corrupt placement files
        }
    }

    private const double TitleStripHeight = 30;
    private const double MinVisibleWidth = 100;

    /// <summary>
    /// Returns <paramref name="saved"/> if its title bar strip is sufficiently visible on a single work area,
    /// otherwise a rectangle limited to the primary work area and centered there. All values are in DIPs.
    /// </summary>
    public static Rect EnsureVisible(Rect saved, IReadOnlyList<Rect> workAreas, Rect primary)
    {
        var strip = new Rect(saved.Left, saved.Top, saved.Width, Math.Min(TitleStripHeight, saved.Height));
        var minWidth = Math.Min(MinVisibleWidth, strip.Width);
        var minHeight = strip.Height / 2;

        foreach (var area in workAreas)
        {
            var visible = Rect.Intersect(strip, area);
            if (!visible.IsEmpty && visible.Width >= minWidth && visible.Height >= minHeight)
                return saved;
        }

        var width = Math.Min(saved.Width, primary.Width);
        var height = Math.Min(saved.Height, primary.Height);
        return new Rect(
            primary.Left + (primary.Width - width) / 2,
            primary.Top + (primary.Height - height) / 2,
            width,
            height);
    }

    // The window has no handle yet when this runs, so the system DPI (the process is system-DPI-aware) converts pixels to DIPs.
    private static (List<Rect> WorkAreas, Rect Primary) GetWorkAreas()
    {
        var scale = GetDpiForSystem() / 96.0;
        var areas = new List<Rect>();
        var primary = Rect.Empty;

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref NativeRect _, IntPtr _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info)) return true;

            var work = info.Work;
            var rect = new Rect(work.Left / scale, work.Top / scale, (work.Right - work.Left) / scale, (work.Bottom - work.Top) / scale);
            areas.Add(rect);
            if ((info.Flags & MonitorInfoPrimary) != 0) primary = rect;
            return true;
        }, IntPtr.Zero);

        if (areas.Count == 0)
        {
            var fallback = SystemParameters.WorkArea;
            areas.Add(fallback);
            primary = fallback;
        }
        else if (primary.IsEmpty)
        {
            primary = areas[0];
        }

        return (areas, primary);
    }

    private const int MonitorInfoPrimary = 1;

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref NativeRect clip, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    /// <summary>
    /// Persists the current window position and size to disk.
    /// </summary>
    public static void Save(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        var placement = new WindowPlacement
        {
            Left = window.RestoreBounds.Left,
            Top = window.RestoreBounds.Top,
            Width = window.RestoreBounds.Width,
            Height = window.RestoreBounds.Height,
            IsMaximized = window.WindowState == WindowState.Maximized
        };

        var json = JsonSerializer.Serialize(placement, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(s_placementPath, json);
    }
}

/// <summary>
/// Serializable window placement data.
/// </summary>
public sealed record WindowPlacement
{
    [JsonPropertyName("left")]
    public double Left { get; init; }

    [JsonPropertyName("top")]
    public double Top { get; init; }

    [JsonPropertyName("width")]
    public double Width { get; init; }

    [JsonPropertyName("height")]
    public double Height { get; init; }

    [JsonPropertyName("isMaximized")]
    public bool IsMaximized { get; init; }
}
