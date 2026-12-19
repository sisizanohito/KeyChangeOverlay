using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

sealed class LayerBindings
{
    public const int RightAlt = -1;
    internal int? Protocol { get; set; }
    readonly Dictionary<int,int> keys = new();
    public LayerBindings() {}
    readonly HashSet<int> toggles = new(), held = new(), latched = new();
    public LayerBindings(Dictionary<int,int> saved, int[]? toggleLayers = null, int? displayBit = null, int[]? cyclePriority = null)
    {
        foreach (var (layer, bit) in saved)
        {
            if (layer is < 0 or > 255 || (bit != RightAlt && bit is < 24 or >= 264))
                throw new InvalidDataException("レイヤーの切り替えキーを確認してください。");
            keys[layer] = bit;
        }
        priority.AddRange((cyclePriority ?? []).Where(keys.ContainsKey).Distinct());
        RebuildGroups();
        SetDisplay(displayBit);
        foreach (int layer in toggleLayers ?? []) SetToggle(layer, true);
    }

    public int Count => keys.Count;
    public int? DisplayBit { get; private set; }
    bool displayDown;
    public bool DisplayPinned { get; private set; }
    public bool UsesLayerKey(int bit) => groups.ContainsKey(bit);
    public void SetDisplay(int? bit)
    {
        if (bit is int value && (value is < 24 or >= 264 || UsesLayerKey(value)))
            throw new InvalidDataException("表示キーには切り替えキーと別のキーを指定してください。");
        DisplayBit = bit;
        displayDown = DisplayPinned = false;
    }
    public bool HasMatrix => DisplayBit.HasValue || keys.Values.Any(bit => bit >= 0);
    public bool HasAlt => keys.ContainsValue(RightAlt);
    public int? For(int layer) => keys.TryGetValue(layer, out int bit) ? bit : null;
    public Dictionary<int,int> Snapshot() => new(keys);
    enum Mode { Block, Transparent, Hold, Toggle, Move }
    readonly record struct Rule(Mode Mode, int Target = -1);
    readonly Dictionary<int, Rule[]> routes = new();
    readonly HashSet<int> viaToggles = new();
    readonly Dictionary<int,int> momentary = new();
    readonly HashSet<int> blocked = new();
    readonly List<int> priority = new();

    static Rule Parse(string code, int count)
    {
        if (code is "KC_TRNS" or "KC_TRANSPARENT" or "_______") return new(Mode.Transparent);
        if (code.Length < 5 || code[2] != '(' || code[^1] != ')' ||
            !int.TryParse(code.AsSpan(3,code.Length-4), out int n) || n < 0 || n >= count)
            return new(Mode.Block);
        return code[..2] switch {
            "TG" => new(Mode.Toggle,n), "MO" => new(Mode.Hold,n), "TO" => new(Mode.Move,n),
            _ => new(Mode.Block)
        };
    }

    public bool FromVia(int layer) => keys.TryGetValue(layer,out int bit) && routes.ContainsKey(bit);
    public void ReadModes(Layout layout, int columns)
    {
        routes.Clear();
        viaToggles.Clear();
        foreach (int bit in groups.Keys)
        {
            if (bit == RightAlt) continue;
            int index = KeyFeedback.KeyIndex(layout,columns,bit,this);
            if (index < 0) continue;
            var rules = layout.Layers.Select(row => Parse(row[index],layout.Layers.Length)).ToArray();
            if (!rules.Any(r => r.Target >= 0)) continue;
            routes[bit] = rules;
            foreach (var rule in rules)
                if (rule.Mode is Mode.Toggle or Mode.Move) viaToggles.Add(rule.Target);
        }
        latched.RemoveWhere(layer => !IsToggle(layer));
    }

    public string Describe(int layer)
    {
        var rules = routes[keys[layer]];
        // Show a complete TO loop in press order, without hiding any other rules.
        var path = new List<int> { 0 };
        while (rules[path[^1]].Mode == Mode.Move)
        {
            int next = rules[path[^1]].Target;
            if (path.Contains(next))
            {
                if (next == 0 && path.Count == rules.Count(r => r.Target >= 0))
                    return "VIA の移動順　" + string.Join(" → ",path.Append(0));
                break;
            }
            path.Add(next);
        }
        return string.Join("　", rules.Select((r,i) => r.Mode switch {
            Mode.Toggle => $"L{i} → {r.Target}（トグル）",
            Mode.Hold => $"L{i} → {r.Target}（ホールド）",
            Mode.Move => $"L{i} → {r.Target}（移動）",
            _ => null
        }).OfType<string>());
    }

    public bool ManualToggle(int layer) => toggles.Contains(layer);
    public int[] ToggleSnapshot() => toggles.Order().ToArray();
    public int[] ToggleLayers() => keys.Keys.Concat(viaToggles).Distinct().Where(IsToggle).Order().ToArray();
    public bool IsToggle(int layer) => viaToggles.Contains(layer) ||
        (!FromVia(layer) && (IsCycle(layer) || toggles.Contains(layer)));
    public void SetToggle(int layer, bool enabled)
    {
        if (enabled && keys.ContainsKey(layer)) toggles.Add(layer);
        else { toggles.Remove(layer); latched.Remove(layer); }
    }
    public void Remove(int layer)
    {
        keys.Remove(layer);
        priority.Remove(layer);
        RebuildGroups();
        SetToggle(layer, false);
    }
    public void Limit(int count)
    {
        foreach (int layer in keys.Keys.Where(i => i >= count).ToArray()) Remove(layer);
    }
    Dictionary<int,int[]> groups = new();
    void RebuildGroups()
    {
        routes.Clear();
        viaToggles.Clear();
        groups = keys.GroupBy(p => p.Value).ToDictionary(g => g.Key, g => g.Select(p => p.Key)
            .OrderBy(i => priority.Contains(i) ? priority.IndexOf(i) : int.MaxValue)
            .ThenBy(i => i).ToArray());
        ClearState();
    }
    public void Set(int layer, int bit)
    {
        if (bit == DisplayBit) throw new InvalidDataException("表示キーと別のキーを指定してください。");
        keys[layer] = bit;
        RebuildGroups();
    }
    public int[] CyclePriority() => priority.ToArray();
    public bool CanMove(int layer,int delta)
    {
        if (!IsCycle(layer)) return false;
        var order = groups[keys[layer]];
        int next = Array.IndexOf(order,layer) + delta;
        return next >= 0 && next < order.Length;
    }
    public void Move(int layer,int delta)
    {
        if (!CanMove(layer,delta)) return;
        var order = groups[keys[layer]];
        int i = Array.IndexOf(order,layer);
        (order[i],order[i+delta]) = (order[i+delta],order[i]);
        priority.RemoveAll(n => keys[n] == keys[layer]);
        priority.AddRange(order);
    }
    public bool IsCycle(int layer) => !FromVia(layer) && keys.TryGetValue(layer, out int bit) && groups[bit].Length > 1;
    public string CycleOrder(int layer)
    {
        var order = groups[keys[layer]];
        return string.Join(" → ", order.Append(order[0]));
    }

    public bool AnyHeld => displayDown || held.Count > 0;
    public bool HasToggles => groups.Count < keys.Count || toggles.Count > 0 || viaToggles.Count > 0;
    public bool IsLatched(int layer) => latched.Contains(layer);
    public void Flip(int layer)
    {
        if (!IsToggle(layer) || latched.Remove(layer)) return;
        if (IsCycle(layer)) foreach (int other in groups[keys[layer]]) latched.Remove(other);
        latched.Add(layer);
    }
    public void ClearToggles() => latched.Clear();
    public void ClearState() { displayDown = DisplayPinned = false; held.Clear(); blocked.Clear(); momentary.Clear(); latched.Clear(); }

    // Track layer changes even while the board is hidden. Empty reports are timer ticks.
    public int VisibleLayer(ReadOnlySpan<byte> report, bool? alt)
    {
        if (DisplayBit is int bit && bit / 8 < report.Length)
        {
            bool down = (report[bit/8] & (1 << (bit%8))) != 0;
            if (down && !displayDown) DisplayPinned = !DisplayPinned;
            displayDown = down;
        }
        int layer = Active(report, alt);
        return DisplayPinned || held.Count > blocked.Count ? Math.Max(0, layer) : -1;
    }

    int Highest()
    {
        int highest = -1;
        foreach (int layer in latched) highest = Math.Max(highest,layer);
        foreach (int layer in momentary.Values) highest = Math.Max(highest,layer);
        return highest;
    }

    // Resolve only on key-down. Releasing MO must undo the original target even
    // if a different layer has since replaced the assignment at this position.
    void Press(int bit, int[] order)
    {
        if (routes.TryGetValue(bit,out var rules))
        {
            int top = Math.Min(Math.Max(0,Highest()),rules.Length-1);
            while (top > 0 && (rules[top].Mode == Mode.Transparent ||
                !latched.Contains(top) && !momentary.ContainsValue(top))) top--;
            var rule = rules[top];
            switch (rule.Mode)
            {
                case Mode.Block:
                case Mode.Transparent: blocked.Add(bit); break;
                case Mode.Hold: momentary[bit] = rule.Target; break;
                case Mode.Toggle:
                    if (!latched.Remove(rule.Target)) latched.Add(rule.Target);
                    break;
                case Mode.Move:
                    momentary.Clear();
                    latched.Clear();
                    if (rule.Target != 0) latched.Add(rule.Target);
                    break;
            }
            return;
        }
        if (order.Length > 1)
        {
            int current = Array.FindIndex(order,latched.Contains);
            Flip(order[(current + 1) % order.Length]);
        }
        else if (toggles.Contains(order[0])) Flip(order[0]);
        else momentary[bit] = order[0];
    }

    // Process releases before new presses within a single matrix sample.
    public int Active(ReadOnlySpan<byte> report, bool? alt)
    {
        foreach (int bit in groups.Keys)
        {
            if (bit == RightAlt ? alt == false : bit/8 < report.Length && (report[bit/8] & (1 << (bit%8))) == 0)
            {
                held.Remove(bit);
                blocked.Remove(bit);
                momentary.Remove(bit);
            }
        }
        foreach (var (bit,order) in groups)
        {
            bool down = bit == RightAlt ? alt == true : bit/8 < report.Length && (report[bit/8] & (1 << (bit%8))) != 0;
            if (down && held.Add(bit)) Press(bit,order);
        }
        return Highest();
    }
}
