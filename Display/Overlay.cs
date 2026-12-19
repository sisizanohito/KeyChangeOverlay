using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Keys = System.Windows.Forms.Keys;

sealed class Overlay : Window
{
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    public Overlay()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowActivated = ShowInTaskbar = false;
        Topmost = true;
        SourceInitialized += (_, _) => {
            var hwnd = new WindowInteropHelper(this).Handle;
            const int extendedStyle = -20, transparent = 0x20, noActivate = 0x08000000, toolWindow = 0x80;
            SetWindowLong(hwnd, extendedStyle,
                GetWindowLong(hwnd, extendedStyle) | transparent | noActivate | toolWindow);
        };
    }

    static TextBlock Text(string value, double size, string color)
    {
        var block = new TextBlock {
            Text = value, FontSize = size, FontWeight = FontWeights.SemiBold,
            FontFamily = new FontFamily("Segoe UI, Yu Gothic UI"), VerticalAlignment = VerticalAlignment.Center
        };
        block.SetResourceReference(TextBlock.ForegroundProperty,color);
        return block;
    }

    readonly Dictionary<int,KeyFace> faces = new();
    Layout? rendered;
    Size natural;
    public void Highlight(KeyFeedback feedback, long now)
    {
        foreach (var (index, face) in faces) face.Set(feedback.Down(index, now));
    }

    public static Border Board(Layout data, Keys key, bool preview = false, Dictionary<int,KeyFace>? keys = null,
        Action<int>? edit = null, Action<int>? select = null)
    {
        int layer = data.Triggers[key];
        var panel = new StackPanel();
        var header = new DockPanel { Margin = new Thickness(6,0,6,12) };
        var hint = Text(data.TimedPreview ? "プレビュー" : data.DisplayPinned ? "表示キーをもう一度押すと閉じる" : "キーを離すと閉じる", 15, "Muted");
        DockPanel.SetDock(hint, Dock.Right);
        header.Children.Add(hint);
        var title = Text($"Layer {layer}", 21, "AccentText");

        header.Children.Add(title);
        if (!preview) panel.Children.Add(header);
        var slots = data.Rows.SelectMany(row => row).Where(s => s.Index >= 0).ToArray();
        double left = slots.Min(s => s.X), top = slots.Min(s => s.Y);
        var canvas = new Canvas {
            Width = (slots.Max(s => s.X + s.Width) - left) * 66,
            Height = (slots.Max(s => s.Y + s.Height) - top) * 63
        };
        panel.Children.Add(canvas);
        foreach (var row in data.Rows)
        {
            foreach (var slot in row)
            {
                if (slot.Index == -1) continue;
                var cap = new Border { Width = slot.Width * 66 - 6, Height = slot.Height * 63 - 6,
                    CornerRadius = new CornerRadius(10) };
                Canvas.SetLeft(cap, (slot.X - left) * 66 + 3);
                Canvas.SetTop(cap, (slot.Y - top) * 63 + 3);
                canvas.Children.Add(cap);
                string original = data.Assignment(data.BaseLayer, slot.Index);
                string label = data.Assignment(layer, slot.Index);
                bool changed = label != original;
                cap.SetResourceReference(Border.BackgroundProperty, changed ? "Accent" : "KeyBg");
                cap.SetResourceReference(Border.BorderBrushProperty, changed ? "AccentEdge" : "KeyEdge");
                cap.BorderThickness = new Thickness(1,1,1,3);
                var grid = new Grid();
                cap.Child = grid;
                var legend = Text(label, changed ? 23 : 19, changed ? "OnAccent" : "KeyText");
                grid.Children.Add(new Viewbox {
                    StretchDirection = StretchDirection.DownOnly,
                    Margin = new Thickness(5, changed ? 12 : 1, 5, 1),
                    Child = legend
                });
                var secondary = changed ? Text(original, 12, "OnAccent") : null;
                if (secondary != null)
                    grid.Children.Add(new Viewbox { HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Top, Height = 15,
                        Margin = new Thickness(6,2,5,0), Child = secondary });
                var face = new KeyFace(cap, legend, secondary);
                keys?.Add(slot.Index, face);
                if (preview)
                {
                    if (select != null)
                    {
                        cap.Cursor = System.Windows.Input.Cursors.Hand;
                        cap.ToolTip = $"{label}　・　クリックで選択";
                    }
                    if (edit != null)
                    {
                        cap.ToolTip = $"{label}　・　右クリックで表示名を編集";
                        cap.MouseRightButtonUp += (_, e) => { e.Handled = true; edit(slot.Index); };
                    }
                    cap.MouseLeftButtonDown += (_, _) => { cap.CaptureMouse(); face.Click(true); };
                    cap.MouseLeftButtonUp += (_, e) => {
                        bool choose = cap.IsMouseCaptured && cap.IsMouseOver;
                        cap.ReleaseMouseCapture();
                        if (choose && select != null) { e.Handled = true; select(slot.Index); }
                    };
                    cap.LostMouseCapture += (_, _) => face.Click(false);
                }
            }
        }
        var board = new Border { CornerRadius = new CornerRadius(21),
            BorderThickness = new Thickness(preview ? 0 : 1),
            Padding = new Thickness(preview ? 0 : 17), Child = panel };
        if (!preview)
        {
            board.SetResourceReference(Border.BackgroundProperty,"PanelBg");
            board.SetResourceReference(Border.BorderBrushProperty,"Edge");
        }
        return board;
    }

    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr handle);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr handle, IntPtr after,
        int x, int y, int width, int height, uint flags);

    public void Display(Layout data, Keys key, System.Drawing.Rectangle area, Placement placement)
    {
        if (!ReferenceEquals(rendered,data))
        {
            faces.Clear();
            var board = Board(data, key, keys: faces);
            board.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            natural = board.DesiredSize;
            Content = new Viewbox { Child = board };
            rendered = data;
        }
        else if (!IsVisible)
            foreach (var face in faces.Values) face.Set(false);
        var handle = new WindowInteropHelper(this).EnsureHandle();
        const uint noActivateOrReorder = 0x0010 | 0x0004;
        // Establish the destination DPI before sizing the WPF content.
        if (!IsVisible)
            SetWindowPos(handle, IntPtr.Zero, area.Left, area.Top, 2, 2, noActivateOrReorder);
        double dpi = GetDpiForWindow(handle) / 96d;
        var frame = placement.Frame(area, natural, dpi);
        Width = frame.Width / dpi;
        Height = frame.Height / dpi;
        Opacity = placement.Opacity / 100d;
        SetWindowPos(handle, IntPtr.Zero, frame.X, frame.Y, frame.Width, frame.Height, noActivateOrReorder);
        Show();
    }
}
