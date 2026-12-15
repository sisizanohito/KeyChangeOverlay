using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

record Slot(int Index, double Width, double X, double Y, double Height);
record Layout(Slot[][] Rows, Dictionary<Keys,int> Triggers, double Opacity,
              string[][] Layers, int BaseLayer, bool Live, ViaDefinition? Definition = null,
              IReadOnlyDictionary<string,string>? Labels = null, bool TimedPreview = false, bool DisplayPinned = false)
{
    public static Layout Create(ViaDefinition d, ushort[][]? raw, string? saved, int layer, bool alt,
        IReadOnlyDictionary<string,string>? labels = null)
    {
        string[][] layers;
        if (saved != null)
        {
            using var doc = JsonDocument.Parse(saved);
            if (doc.RootElement.TryGetProperty("vendorProductId", out var id) && id.GetInt64() != d.Id)
                throw new InvalidDataException("保存 JSON の機種が一致しません。");
            layers = doc.RootElement.GetProperty("layers").Deserialize<string[][]>()!;
        }
        else if (raw != null) layers = raw.Select(row => row.Select(d.Decode).ToArray()).ToArray();
        else throw new InvalidDataException("VIA の保存 JSON を選択してください。");
        if (layers == null || layers.Length <= layer || layer < 0 ||
            layers.Any(l => l == null || l.Length != d.Size || l.Any(string.IsNullOrEmpty)))
            throw new InvalidDataException("レイヤー数または配列のサイズが一致しません。");
        if (saved != null)
            foreach (var row in layers)
                for (int i = 0; i < row.Length; i++)
                    if (row[i].StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                        ushort.TryParse(row[i].AsSpan(2), System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo.InvariantCulture, out ushort code) &&
                        (code is 0 or 1 or >= 0x5200 and < 0x5240 or >= 0x5260 and < 0x5280 ||
                         code >= 0x7f00 && code - 0x7f00 < d.Custom.Length))
                        row[i] = d.Decode(code);
        return new(d.Rows, new() { [alt ? Keys.RMenu : Keys.None] = layer }, .89, layers, 0, saved == null, d, labels);
    }

    public string LabelKey(int layer, int index) => $"{layer}:{index}:{Code(layer,index)}";

    public Layout ShowLayer(int layer, bool alt, bool timedPreview = false, bool pinned = false)
    {
        var key = alt ? Keys.RMenu : Keys.None;
        return TimedPreview == timedPreview && DisplayPinned == pinned &&
               Triggers.TryGetValue(key, out int shown) && shown == layer
            ? this : this with { Triggers = new() { [key] = layer }, TimedPreview = timedPreview, DisplayPinned = pinned };
    }

    public string Code(int layer, int index)
    {
        var code = Layers[layer][index];
        return code is "KC_TRNS" or "KC_TRANSPARENT" or "_______" ? Layers[BaseLayer][index] : code;
    }

    public string DefaultLabel(int layer, int index)
    {
        if (layer != BaseLayer && Layers[layer][index] is "KC_TRNS" or "KC_TRANSPARENT" or "_______")
            return Assignment(BaseLayer,index);
        string code = Code(layer,index);
        return Definition?.CustomLabel(code) ?? (code is "KC_NO" or "XXXXXXX" ? "—" : code);
    }

    public string Assignment(int layer, int index) =>
        Labels != null && Labels.TryGetValue(LabelKey(layer,index), out var text) && !string.IsNullOrWhiteSpace(text)
            ? text : DefaultLabel(layer,index);

    public static string WindowsKey(string code) => code switch {
        "MO(1)" => "Fn", "KC_UP" => "↑", "KC_DOWN" => "↓", "KC_LEFT" => "←", "KC_RGHT" or "KC_RIGHT" => "→",
        "KC_NO" or "XXXXXXX" => "—", "KC_SPC" => "Space", "KC_BSPC" => "Backspace",
        "KC_ENT" => "Enter", "KC_COMM" => ",", "KC_DOT" => ".", "KC_SLSH" => "/",
        "KC_SCLN" => ";", "KC_QUOT" => "'", "KC_MINS" => "-", "KC_EQL" => "=",
        "KC_LBRC" => "[", "KC_RBRC" => "]", "KC_BSLS" => "\\",
        _ => code.StartsWith("KC_") ? code[3..] : code
    };
}
