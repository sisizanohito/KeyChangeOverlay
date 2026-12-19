using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Rectangle = System.Drawing.Rectangle;
using Screen = System.Windows.Forms.Screen;

record DisplayTarget(string Id, string Name, Rectangle Area, bool Primary, double DpiScale = 1)
{
    public override string ToString() => Name;

    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct MonitorInfo
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string Description;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string Key;
    }
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern bool EnumDisplayDevicesW(string device, int index, ref MonitorInfo info, int flags);

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromPoint(System.Drawing.Point point, uint flags);
    [DllImport("shcore.dll")]
    static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);

    public static DisplayTarget[] Connected() => Screen.AllScreens.OrderBy(s => s.DeviceName).Select(screen => {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        string id = EnumDisplayDevicesW(screen.DeviceName, 0, ref info, 1) && !string.IsNullOrEmpty(info.Id)
            ? info.Id : screen.DeviceName;
        string number = screen.DeviceName.Split("DISPLAY").Last();
        var bounds = screen.Bounds;
        var monitor = MonitorFromPoint(bounds.Location, 2);
        double scale = GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 ? dpi / 96d : 1;
        return new DisplayTarget(id, $"ディスプレイ {number}    ·    {bounds.Width} × {bounds.Height}" +
            (screen.Primary ? "    (メイン)" : ""), screen.WorkingArea, screen.Primary, scale);
    }).ToArray();
}

record Placement(string Target = "primary", double X = .5, double Y = 1, int Width = 60, int Opacity = 89)
{
    static string FileName => Path.Combine(Profile.StoreDirectory, "display.json");
    public static Placement Load()
    {
        try
        {
            var p = JsonSerializer.Deserialize<Placement>(File.ReadAllText(FileName));
            if (p is { Target: not null, X: >= 0 and <= 1, Y: >= 0 and <= 1,
                       Width: >= 25 and <= 95, Opacity: >= 30 and <= 100 }) return p;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }
    public void Save()
    {
        Directory.CreateDirectory(Profile.StoreDirectory);
        File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(this));
        File.Move(FileName + ".tmp", FileName, true);
    }

    public DisplayTarget[] Resolve(DisplayTarget[] devices)
    {
        if (Target == "all" || devices.Length == 0) return devices;
        return [devices.FirstOrDefault(s => s.Id == Target) ?? devices.FirstOrDefault(s => s.Primary) ?? devices[0]];
    }

    public Rectangle Frame(Rectangle area, Size natural, double dpi)
    {
        double scale = Math.Min(1.5 * dpi, Math.Min(area.Width * Width / 100d / natural.Width,
                                                     area.Height * .80 / natural.Height));
        int w = Math.Max(1, (int)Math.Round(natural.Width * scale));
        int h = Math.Max(1, (int)Math.Round(natural.Height * scale));
        int padX = (int)(area.Width * .02), padY = (int)(area.Height * .045);
        return new(area.Left + padX + (int)Math.Round((area.Width - w - 2*padX) * X),
                   area.Top + padY + (int)Math.Round((area.Height - h - 2*padY) * Y), w, h);
    }
}

sealed class OverlayGroup : IDisposable
{
    readonly List<Overlay> windows = new();
    DisplayTarget[] last = [];
    Layout? shown;
    public Placement Settings { get; set; } = Placement.Load();

    public void Display(Layout layout)
    {
        shown = layout;
        last = DisplayTarget.Connected();
        var targets = Settings.Resolve(last);
        while (windows.Count > targets.Length)
        {
            windows[^1].Close();
            windows.RemoveAt(windows.Count - 1);
        }
        while (windows.Count < targets.Length) windows.Add(new Overlay());
        for (int i = 0; i < targets.Length; i++)
            windows[i].Display(layout, layout.Triggers.Keys.First(), targets[i].Area, Settings);
    }
    public void Reposition()
    {
        if (shown != null && !last.SequenceEqual(DisplayTarget.Connected())) Display(shown);
    }
    public void Highlight(KeyFeedback keys, long now)
    {
        foreach (var w in windows) w.Highlight(keys, now);
    }
    public void Hide()
    {
        shown = null;
        foreach (var w in windows) w.Hide();
    }
    public void Dispose()
    {
        foreach (var w in windows) w.Close();
        windows.Clear();
    }
}
