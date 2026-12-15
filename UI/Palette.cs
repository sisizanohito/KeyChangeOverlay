using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;

record Palette(string Id, string Name, string Hex, string Window = "#14171D",
               string Panel = "#1B2028", string Key = "#292E37")
{
    public override string ToString() => Name;

    public static readonly Palette[] Choices = [
        new("white", "ホワイト", "#1963C6", "#FFFFFF", "#F3F6FA", "#E3EAF3"),
        new("dark", "ダーク", "#89EBD0"),
        new("sand", "サンド", "#A34622", "#FFFBF4", "#F8F0E3", "#EFE1CC"),
        new("night", "ナイトブルー", "#90BCFF", "#10192B", "#18263D", "#263957"),
        new("sky", "スカイブルー", "#81C9FF"),
        new("lavender", "ラベンダー", "#C0ABFF"),
        new("rose", "ローズ", "#FF9FBE"),
        new("lime", "ライム", "#C3EB80"),
        new("silver", "シルバー", "#DBE2EE")
    ];
    public static Palette Current { get; private set; } = Choices[0];
    public static Palette? Custom { get; private set; }
    internal static string FileName => Path.Combine(Profile.StoreDirectory, "theme.txt");
    internal static bool Valid(string s) => s.Length == 7 && s[0] == '#' && s.Skip(1).All(char.IsAsciiHexDigit);
    internal static Palette CreateCustom(string window, string panel, string key, string accent)
        => new("custom", "カスタム", accent, window, panel, key);

    public static void Load()
    {
        string[] lines = [];
        try { if (File.Exists(FileName)) lines = File.ReadAllLines(FileName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var id = lines.FirstOrDefault()?.Trim();
        Custom = lines.Length == 5 && lines.Skip(1).All(Valid)
            ? CreateCustom(lines[1],lines[2],lines[3],lines[4]) : null;
        if (Custom is { Compatible: false }) Custom = null;
        Current = (id switch {
            "mint" => Choices[1],
            "custom" => Custom,
            _ => Choices.FirstOrDefault(p => p.Id == id)
        }) ?? Choices[0];
        Current.Apply();
    }

    public void Save()
    {
        var custom = Id == "custom" ? this : Custom;
        Directory.CreateDirectory(Profile.StoreDirectory);
        File.WriteAllLines(FileName + ".tmp", custom == null ? [Id] :
            [Id,custom.Window,custom.Panel,custom.Key,custom.Hex]);
        File.Move(FileName + ".tmp",FileName,true);
        Custom = custom;
        Current = this;
        Apply();
    }

    internal static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    static Color Mix(Color a, Color b, double factor)
    {
        byte Blend(byte x,byte y) => (byte)Math.Round(x + (y-x)*factor);
        return Color.FromRgb(Blend(a.R,b.R),Blend(a.G,b.G),Blend(a.B,b.B));
    }

    static double Luminance(Color c) => .2126*c.ScR + .7152*c.ScG + .0722*c.ScB;
    static double Contrast(Color a, Color b)
    {
        var x = Luminance(a) + .05;
        var y = Luminance(b) + .05;
        return Math.Max(x,y)/Math.Min(x,y);
    }
    static Color Ink(Color bg)
    {
        var navy = Color.FromRgb(26,34,49);
        return Contrast(bg,navy) >= 7 ? navy : Luminance(bg) > .179 ? Colors.Black : Colors.White;
    }

    // Window and panel share labels. Key and accent backgrounds have independent ink.
    internal bool Compatible => Contrast(Parse(Panel),Ink(Parse(Window))) >= 4.5;

    internal void Apply(ResourceDictionary? resources = null)
    {
        resources ??= Application.Current.Resources;
        void Set(string name, Color value) => resources[name] = new SolidColorBrush(value);
        var window = Parse(Window);
        var panel = Parse(Panel);
        var key = Parse(Key);
        var accent = Parse(Hex);
        var text = Ink(window);
        var tint = Mix(panel,accent,.10);
        Color Readable(Color color)
        {
            for (int i = 0; i <= 20; i++)
            {
                var candidate = Mix(color,text,i/20d);
                if (Contrast(candidate,window) >= 4.5 && Contrast(candidate,panel) >= 4.5 &&
                    Contrast(candidate,tint) >= 4.5) return candidate;
            }
            return text;
        }
        Set("WindowBg",window);
        Set("PanelBg",panel);
        Set("Text",text);
        Set("Muted",Readable(Mix(window,text,.65)));
        Set("Line",Mix(panel,text,.16));
        Set("Edge",Mix(panel,text,.30));
        Set("ControlBg",Mix(panel,text,.07));
        Set("KeyBg",key);
        Set("KeyText",Ink(key));
        Set("KeyEdge",Mix(key,Ink(key),.23));
        Set("Accent",accent);
        Set("AccentText",Readable(accent));
        Set("OnAccent",Ink(accent));
        Set("AccentTint",tint);
        Set("AccentOutline",Mix(panel,accent,.45));
        Set("AccentEdge",Mix(accent,Colors.Black,.25));
        Set("AccentLight",Mix(accent,Ink(accent),.18));
        resources["AccentGradient"] = new LinearGradientBrush(Mix(accent,Colors.White,.09),accent,85);
    }
}

