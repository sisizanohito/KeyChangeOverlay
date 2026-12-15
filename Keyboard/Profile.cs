using System;
using System.IO;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

record Profile(string Definition, string? Saved, int Layer, int Bit, Dictionary<string,string>? Labels = null,
               Dictionary<int,int>? LayerKeys = null, int[]? ToggleLayers = null, int? DisplayBit = null,
               int[]? CyclePriority = null)
{
    // Older profiles stored just the selected layer and its trigger.
    public LayerBindings Bindings() => new(LayerKeys ?? new() { [Layer] = Bit }, ToggleLayers, DisplayBit, CyclePriority);
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 2_000_000 };

    public static async Task<string> Lookup(Device device, int version, CancellationToken token)
    {
        string folder = version >= 11 ? "v3" : "v2";
        string json = await Client.GetStringAsync($"https://usevia.app/definitions/{folder}/{device.Id}.json", token);
        ViaDefinition.Parse(json, device.Id);
        return json;
    }

    internal static string StoreDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KeyChangeOverlay");

    public static string PathFor(Device device)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(device.Product)))[..16];
        return Path.Combine(StoreDirectory, $"{device.Id:X8}-{hash}.json");
    }

    public static Profile? Find(Device device)
    {
        string path = PathFor(device);
        if (!File.Exists(path)) return null;
        var p = JsonSerializer.Deserialize<Profile>(File.ReadAllText(path))!;
        ViaDefinition.Parse(p.Definition, device.Id);
        if (p.Layer < 0 || p.Layer > 255 || (p.Bit != -1 && p.Bit is < 24 or >= 264))
            throw new InvalidDataException("登録情報を確認してください。");
        _ = p.Bindings();
        return p;
    }

    public void Store(Device device)
    {
        string path = PathFor(device);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this));
        File.Move(temp, path, true);
    }
}
