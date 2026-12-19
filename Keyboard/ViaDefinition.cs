using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

record ViaDefinition(Slot[][] Rows, string[] Custom, int Size, uint Id, string Name, int Columns)
{
    public string[] ShortNames { get; init; } = [];

    static string Field(JsonElement entry, string field) =>
        entry.TryGetProperty(field, out var value) ? value.GetString()?.Trim() ?? "" : "";

    public string? CustomLabel(string code)
    {
        int i = Array.IndexOf(Custom, code);
        if (i < 0 && code.StartsWith("CUSTOM(", StringComparison.OrdinalIgnoreCase) &&
            code.EndsWith(')') && int.TryParse(code.AsSpan(7, code.Length-8), out int n)) i = n;
        if (i < 0 || i >= Custom.Length) return null;
        return i < ShortNames.Length && !string.IsNullOrWhiteSpace(ShortNames[i]) ? ShortNames[i] : Custom[i];
    }
    static double Number(JsonElement obj, string key, double fallback = 0) =>
        obj.TryGetProperty(key, out var value) ? value.GetDouble() : fallback;

    public static ViaDefinition Parse(string json, uint expected)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("layers", out _))
            throw new InvalidDataException("これは割り当ての保存データです。先にメーカー配布のVIAレイアウトJSONを選んでください。");
        var matrix = root.GetProperty("matrix");
        int rows = matrix.GetProperty("rows").GetInt32(), cols = matrix.GetProperty("cols").GetInt32();
        if (rows is < 1 or > 128 || cols is < 1 or > 128)
            throw new InvalidDataException("VIA のマトリクスサイズが不正です。");
        int Id(string name)
        {
            var value = root.GetProperty(name);
            return value.ValueKind == JsonValueKind.Number ? value.GetInt32()
                : Convert.ToInt32(value.GetString(), 16);
        }
        uint id = root.TryGetProperty("vendorProductId", out var combined)
            ? combined.GetUInt32() : checked((uint)Id("vendorId") * 65536 + (uint)Id("productId"));
        if (id != expected) throw new InvalidDataException("機種 ID が一致しません。接続方式とモデルに合った JSON を選んでください。");
        string name = root.GetProperty("name").GetString() ?? "VIA";
        var entries = root.TryGetProperty("customKeycodes", out var codes) && codes.ValueKind == JsonValueKind.Array
            ? codes.EnumerateArray().ToArray() : [];
        var custom = entries.Select((c,i) => Field(c,"name") is { Length: > 0 } nameCode
            ? nameCode : $"0x{0x7f00+i:X4}").ToArray();
        var result = new List<Slot[]>();
        var used = new HashSet<int>();
        var detachedEnter = new HashSet<int>();
        double y = 0;
        var layouts = root.GetProperty("layouts");
        if (layouts.TryGetProperty("keys", out var compiled))
        {
            var flat = new List<Slot>();
            foreach (var key in compiled.EnumerateArray())
            {
                int r = key.GetProperty("row").GetInt32(), c = key.GetProperty("col").GetInt32();
                if (r < 0 || r >= rows || c < 0 || c >= cols || Number(key,"r") != 0)
                    throw new InvalidDataException("未対応のキー位置または回転があります。");
                if (used.Add(r * cols + c)) flat.Add(new(r * cols + c, Number(key,"w",1),
                    Number(key,"x"), Number(key,"y"), Number(key,"h",1)));
            }
            result.AddRange(flat.GroupBy(k => k.Y).Select(g => g.ToArray()));
        }
        else foreach (var row in layouts.GetProperty("keymap").EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array) continue;
            var line = new List<Slot>();
            double x = 0, w = 1, h = 1;
            double mainWidth = result.Count == 0 ? double.PositiveInfinity :
                result.Max(previous => previous.Max(k => k.X + k.Width));
            bool extra = false;
            foreach (var item in row.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object)
                {
                    if (Number(item,"r") != 0) throw new InvalidDataException("回転キーには未対応です。");
                    x += Number(item, "x");
                    y += Number(item, "y");
                    w = Number(item, "w", w);
                    h = Number(item, "h", h);
                    extra |= item.TryGetProperty("w2", out _) && Number(item, "x") >= 1;
                    continue;
                }
                var fields = item.GetString()!.Split('\n');
                var coords = fields[0].Split(',');
                if (coords.Length != 2 || !int.TryParse(coords[0], out int r) ||
                    !int.TryParse(coords[1], out int c) || r < 0 || r >= rows || c < 0 || c >= cols ||
                    !(w >= .25 && w <= 20 && h >= .25 && h <= 10 && Math.Abs(x) < 200 && Math.Abs(y) < 200))
                    throw new InvalidDataException($"VIA キー位置が不正です ({fields[0]})");
                int index = r * cols + c;
                bool alternate = fields.Length > 3 && fields[3].Contains(',') && !fields[3].EndsWith(",0");
                if (extra) detachedEnter.Add(r);
                bool detached = detachedEnter.Contains(r) && x > mainWidth + .25;
                if (!extra && !alternate && !detached && used.Add(index))
                    line.Add(new Slot(index, w, x, y, h));
                x += w;
                w = h = 1;
                extra = false;
            }
            if (line.Count > 0) result.Add(line.ToArray());
            y++;
        }
        if (used.Count == 0) throw new InvalidDataException("VIAレイアウトJSONにキーがありません。");
        if (result.SelectMany(row => row).Any(k => !(k.Width >= .25 && k.Width <= 20 &&
            k.Height >= .25 && k.Height <= 10 && Math.Abs(k.X) < 200 && Math.Abs(k.Y) < 200)))
            throw new InvalidDataException("キーの寸法を確認してください。");
        return new(result.ToArray(), custom, rows * cols, id, name, cols) {
            ShortNames = entries.Select(c => Field(c,"shortName")).ToArray()
        };
    }

    static readonly string[] Basic = ("KC_NO KC_TRNS ? ? A B C D E F G H I J K L M N O P Q R S T U V W X Y Z " +
        "1 2 3 4 5 6 7 8 9 0 Enter Esc Backspace Tab Space - = [ ] \\ # ; ' " +
        "\u0060 , . / Caps F1 F2 F3 F4 F5 F6 F7 F8 F9 F10 F11 F12 PrtSc Scroll Pause Ins Home PgUp Del End PgDn → ← ↓ ↑ " +
        "Num / * - + Enter 1 2 3 4 5 6 7 8 9 0 .").Split(' ');
    static readonly string[] Mods = "Ctrl Shift Alt Win RCtrl RShift RAlt RWin".Split(' ');
    static readonly string[] Media = "KC_MUTE KC_VOLU KC_VOLD KC_MNXT KC_MPRV KC_MSTP KC_MPLY".Split(' ');
    static readonly string[] Lighting = "RGB_TOG RGB_MOD RGB_RMOD RGB_HUI RGB_HUD RGB_SAI RGB_SAD RGB_VAI RGB_VAD RGB_SPI RGB_SPD".Split(' ');

    public string Decode(ushort code) => code switch {
        < 0x64 => Basic[code],
        >= 0x68 and <= 0x73 => $"F{code - 0x68 + 13}",
        >= 0xa8 and <= 0xae => Media[code - 0xa8],
        >= 0xe0 and <= 0xe7 => Mods[code - 0xe0],
        >= 0x5200 and < 0x5220 => $"TO({code - 0x5200})",
        >= 0x5220 and < 0x5240 => $"MO({code - 0x5220})",
        >= 0x5260 and < 0x5280 => $"TG({code - 0x5260})",
        >= 0x7820 and <= 0x782a => Lighting[code - 0x7820],
        0x7c00 => "Reset",
        >= 0x7f00 when code - 0x7f00 < Custom.Length => Custom[code - 0x7f00],
        _ => $"0x{code:X4}"
    };
}
