using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

record Device(string Path, uint Id, string Product)
{
    public override string ToString() => $"{Product}    ·    {Id >> 16:X4}  /  {Id & 65535:X4}";
}
static class Receiver
{
    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_List_SizeW(out uint size, ref Guid guid, string? device, uint flags);
    [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string? device, [Out] char[] list, uint size, uint flags);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle file, out IntPtr data);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data, [Out] ushort[] caps);

    [DllImport("hid.dll")] static extern bool HidD_GetProductString(SafeFileHandle file, byte[] text, int size);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr attributes,
        uint mode, uint flags, IntPtr template);
    public static FileStream Open(Device device) =>
        new(device.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite, 1, true);

    public static IEnumerable<Device> Scan()
    {
        HidD_GetHidGuid(out var guid);
        if (CM_Get_Device_Interface_List_SizeW(out var n, ref guid, null, 0) != 0)
            throw new IOException("HID 一覧を取得できません。");
        var chars = new char[n];
        if (CM_Get_Device_Interface_ListW(ref guid, null, chars, n, 0) != 0)
            throw new IOException("HID 一覧が変わりました。");
        foreach (var path in new string(chars).Split('\0'))
        {
            var match = Regex.Match(path, @"^\\\\\?\\hid#vid_([a-f0-9]{4})&pid_([a-f0-9]{4})", RegexOptions.IgnoreCase);
            if (!match.Success) continue;
            uint id = Convert.ToUInt32(match.Groups[1].Value + match.Groups[2].Value, 16);
            using var file = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (!file.IsInvalid && HidD_GetPreparsedData(file, out var data))
            {
                try {
                    var caps = new ushort[32];
                    if (HidP_GetCaps(data, caps) == 0x110000 && caps[0] == 0x61 &&
                        caps[1] == 0xff60 && caps[2] == 33 && caps[3] == 33)
                    {
                        var bytes = new byte[252];
                        string product = HidD_GetProductString(file, bytes, bytes.Length)
                            ? Encoding.Unicode.GetString(bytes).TrimEnd('\0') : "VIA HID";
                        yield return new(path, id, product);
                    }
                }
                finally { HidD_FreePreparsedData(data); }
            }

        }
    }

    static async Task<byte[]> Query(FileStream file, CancellationToken stop, params byte[] request)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(600);
        var report = new byte[33];
        request.CopyTo(report, 1);
        await file.WriteAsync(report, timeout.Token).ConfigureAwait(false);
        while (true)
        {
            int length = await file.ReadAsync(report, timeout.Token).ConfigureAwait(false);
            if (length != 33) throw new IOException("VIA 応答サイズが不正です。");
            if (report.AsSpan(1, request.Length).SequenceEqual(request)) return report;
        }
    }

    public static async Task<ushort[][]> Keymap(FileStream file, int keys, CancellationToken stop, Func<Task>? poll = null)
    {
        int count = (await Query(file, stop, 0x11))[2];
        if (count is < 2 or > 16) throw new IOException("VIA レイヤー数が不正です。");
        if (keys * count * 2 > 65536) throw new IOException("配列が大きすぎます。");
        var layers = new ushort[count][];
        for (int layer = 0; layer < count; layer++)
        {
            var codes = layers[layer] = new ushort[keys];
            for (int start = 0; start < keys; start += 14)
            {
                if (poll != null) await poll();
                int offset = (layer * keys + start) * 2;
                int size = Math.Min(14, keys - start);
                var reply = await Query(file, stop, 0x12, (byte)(offset >> 8), (byte)offset, (byte)(size * 2));
                for (int i = 0; i < size; i++)
                    codes[start + i] = (ushort)((reply[5 + i * 2] << 8) | reply[6 + i * 2]);
            }
        }
        if (Array.TrueForAll(layers[0], code => code <= 1)) throw new IOException("空のキーマップです。");
        return layers;
    }


    public static Task<byte[]> Matrix(FileStream file, CancellationToken stop) => Query(file, stop, 2, 3);

    public static async Task<int> Version(FileStream file, CancellationToken stop)
    {
        var r = await Query(file, stop, 1);
        return r[2] * 256 + r[3];
    }

    // Require a single stable bit and a release. No key history is retained.
    public static async Task<int> Learn(Device device, Action<int,double> progress, CancellationToken stop)
    {
        using var file = Open(device);
        var baseline = await Matrix(file, stop);
        progress(-1,0);
        int candidate = -1;
        long started = 0;
        bool ready = false;
        long deadline = Environment.TickCount64 + 30000;
        while (Environment.TickCount64 < deadline)
        {
            await Task.Delay(35, stop);
            var next = await Matrix(file, stop);
            stop.ThrowIfCancellationRequested();
            int bit = -1;
            for (int i = 3; i < next.Length; i++)
            {
                uint delta = (uint)(next[i] ^ baseline[i]);
                if (delta == 0) continue;
                if (bit != -1 || !System.Numerics.BitOperations.IsPow2(delta) || next[i] < baseline[i])
                    throw new IOException("他のキーを離して、登録するキーだけでもう一度お試しください。");
                bit = i * 8 + System.Numerics.BitOperations.TrailingZeroCount(delta);
            }
            if (bit < 0)
            {
                if (ready) return candidate;
                if (candidate >= 0) progress(-1,-1);
                candidate = -1;
                continue;
            }
            if (candidate >= 0 && candidate != bit)
                throw new IOException("キーが途中で変わりました。1 つのキーだけを押してください。");
            if (candidate < 0)
            {
                candidate = bit;
                started = Environment.TickCount64;
                deadline = started + 10000;
            }
            double fraction = Math.Min(1, (Environment.TickCount64 - started) / 800d);
            if (!ready) progress(bit, fraction);
            ready = fraction >= 1;
        }
        throw new IOException("キーの押下と解放を確認できませんでした。キーから手を離して、もう一度お試しください。");
    }
}
