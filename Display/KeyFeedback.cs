using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

// Keep only a short visual hold for each visible key. Nothing is written to disk.
sealed class KeyFeedback(int columns, LayerBindings bindings)
{
    public KeyFeedback(int columns, int trigger) : this(columns, new LayerBindings(new() { [1] = trigger })) { }
    readonly Dictionary<int,long> until = new();
    const int HoldMs = 105;
    public void Clear() => until.Clear();
    public bool Down(int index, long now) => until.TryGetValue(index, out var end) && now < end;

    static int Bit(int index, int start, int columns)
    {
        int stride = (columns + 7) / 8;
        int col = index % columns;
        return 8 * (start + index / columns * stride + stride - 1 - col / 8) + col % 8;
    }

    internal static int? LayoutBit(Layout data, int columns, LayerBindings bindings, int index)
    {
        if (index < 0) return null;
        int bit = Bit(index, MatrixStart(data, columns, bindings), columns);
        return bit < 264 && KeyIndex(data, columns, bit, bindings) == index ? bit : null;
    }

    internal static byte[] CaptureMask(Layout data, int columns, LayerBindings bindings)
    {
        var mask = new byte[33];
        int start = MatrixStart(data, columns, bindings);
        foreach (var row in data.Rows)
            foreach (var key in row)
            {
                Include(Bit(key.Index, start, columns));
                if (bindings.Protocol == null && start == 3) Include(Bit(key.Index, 4, columns));
            }
        return mask;

        void Include(int bit)
        {
            if (bit / 8 < mask.Length) mask[bit / 8] |= (byte)(1 << (bit % 8));
        }
    }

    static int Target(string code)
    {
        if (code == "Fn") return 1;
        if (!code.StartsWith("MO(") && !code.StartsWith("LT(") && !code.StartsWith("TO(") && !code.StartsWith("TG(")) return -1;
        int end = code.AsSpan(3).IndexOfAny(',',')');
        return end > 0 && int.TryParse(code.AsSpan(3,end),out int layer) ? layer : -1;
    }

    internal static int KeyIndex(Layout data, int columns, int bit, LayerBindings bindings)
    {
        int start = MatrixStart(data, columns, bindings);
        foreach (var row in data.Rows)
            foreach (var key in row)
                if (Bit(key.Index,start,columns) == bit) return key.Index;
        return -1;
    }

    static int MatrixStart(Layout data, int columns, LayerBindings bindings)
    {
        // VIA 12 added a row offset before the matrix. Keep stored trigger
        // bits in raw HID coordinates, including the report ID.
        if (bindings.Protocol is int version) return version >= 12 ? 4 : 3;
        // Older devices may not answer the protocol query.
        foreach (var row in data.Rows)
            foreach (var key in row)
            {
                int layer = Target(data.Layers[data.BaseLayer][key.Index]);
                if (layer >= 0 && Bit(key.Index,4,columns) == bindings.For(layer)) return 4;
            }
        return 3;
    }

    public static string DisplayName(Layout data, int columns, int bit, LayerBindings bindings)
    {
        int index = KeyIndex(data, columns, bit, bindings);
        return index < 0 ? "登録済み" : data.Layers[data.BaseLayer][index];
    }

    public void Sample(Layout data, byte[] report, long now)
    {
        int start = MatrixStart(data, columns, bindings);
        foreach (var row in data.Rows)
            foreach (var key in row)
            {
                int bit = Bit(key.Index,start,columns);
                if (bit / 8 < report.Length && (report[bit/8] & (1 << (bit%8))) != 0)
                    until[key.Index] = now + HoldMs;
            }
    }

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    public void SampleWindows(Layout data, long now)
    {
        // When matrix reports aren't available, only test mapped Windows keys while visible.
        foreach (var row in data.Rows)
            foreach (var slot in row)
            {
                string label = Layout.WindowsKey(data.Layers[data.BaseLayer][slot.Index]);
                int vk = label switch {
                    "↑"=>38, "↓"=>40, "←"=>37, "→"=>39, "Enter"=>13, "Space"=>32, "Esc"=>27,
                    "Tab"=>9, "Backspace"=>8, "RAlt"=>165, "Alt"=>164, "Ctrl"=>162, "RCtrl"=>163,
                    "Shift"=>160, "RShift"=>161, "Del"=>46, "Home"=>36, "End"=>35,
                    _ when label.Length == 1 && char.IsAsciiLetterOrDigit(label[0]) => char.ToUpperInvariant(label[0]),
                    _ when label.StartsWith('F') && int.TryParse(label.AsSpan(1),out int n) && n is >= 1 and <= 24 => 111+n,
                    _ => 0
                };
                if (vk > 0 && GetAsyncKeyState(vk) < 0) until[slot.Index] = now + HoldMs;
            }
    }
}

sealed class KeyFace(Border cap, TextBlock label, TextBlock? original)
{

    static readonly Brush Pressed = new SolidColorBrush(Color.FromRgb(255,191,108));
    static readonly Brush Dark = new SolidColorBrush(Color.FromRgb(57,32,8));
    static readonly DropShadowEffect Glow = new() {
        Color = Color.FromRgb(255,175,76), BlurRadius = 15, ShadowDepth = 0, Opacity = .65
    };
    bool down;
    bool clicked;
    bool physical;
    public void Click(bool pressed)
    {
        clicked = pressed;
        Set(physical);
    }
    public void Set(bool pressed)
    {
        physical = pressed;
        pressed |= clicked;
        if (down == pressed) return;
        down = pressed;
        if (down)
        {
            cap.Background = Pressed;
            cap.BorderBrush = Brushes.LemonChiffon;
            label.Foreground = Dark;
            if (original != null) original.Foreground = Dark;
        }
        else
        {
            cap.SetResourceReference(Border.BackgroundProperty, original == null ? "KeyBg" : "Accent");
            cap.SetResourceReference(Border.BorderBrushProperty, original == null ? "KeyEdge" : "AccentEdge");
            label.SetResourceReference(TextBlock.ForegroundProperty, original == null ? "KeyText" : "OnAccent");
            original?.SetResourceReference(TextBlock.ForegroundProperty,"OnAccent");
        }
        cap.BorderThickness = down ? new Thickness(2) : new Thickness(1,1,1,3);
        cap.RenderTransform = down ? new TranslateTransform(0,2) : Transform.Identity;
        cap.Effect = down ? Glow : null;

        if (original != null) original.Opacity = down ? .75 : 1;
    }
}
