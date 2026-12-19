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

    internal static async Task<int?> TryVersion(FileStream file, CancellationToken stop)
    {
        try
        {
            int version = await Version(file, stop);
            return version is >= 7 and <= 255 ? version : null;
        }
        catch (Exception ex) when (!stop.IsCancellationRequested && ex is IOException or OperationCanceledException)
        {
            return null;
        }
    }

    public static Task<int> Learn(Device device, byte[] mask, IProgress<(int,double)> progress, CancellationToken stop, RegistrationLog log)
        => RunCapture((ready, token) => Capture(device, mask, progress, ready, token, log), stop);

    // Opening the HID handle is synchronous. Bound the caller's wait even if
    // the driver does not complete a cancelled operation promptly.
    internal static async Task<int> RunCapture(Func<Action,CancellationToken,Task<int>> capture,
        CancellationToken stop, int preparationMs = 3000)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(preparationMs);
        var token = limit.Token;
        var work = Task.Run(() => capture(() => limit.CancelAfter(45000), token), token);
        return await work.WaitAsync(token).ConfigureAwait(false);
    }

    // Require a single stable bit and a release. No key history is retained.
    static async Task<int> Capture(Device device, byte[] mask, IProgress<(int,double)> progress, Action prepared, CancellationToken stop, RegistrationLog log)
    {
        log.Write("opening HID");
        using var file = Open(device);
        stop.ThrowIfCancellationRequested();
        log.Write("requesting initial matrix");
        var capture = new KeyCapture(mask);
        var report = await Matrix(file, stop);
        stop.ThrowIfCancellationRequested();
        prepared();
        log.Write("initial matrix received, polling");
        long deadline = Environment.TickCount64 + 30000;
        int previous = int.MinValue;
        double fraction = 0;
        while (true)
        {
            long now = Environment.TickCount64;
            if (capture.Sample(report, now)) return capture.Candidate;
            if ((capture.SawInput || capture.Candidate != KeyCapture.ReleaseAll) &&
                (previous != capture.Candidate || fraction != capture.Fraction))
            {
                previous = capture.Candidate;
                fraction = capture.Fraction;
                progress.Report((previous, fraction));
                if (fraction == 1) deadline = now + 10000;
            }
            if (now >= deadline) break;
            await Task.Delay(35, stop);
            report = await Matrix(file, stop);
            stop.ThrowIfCancellationRequested();
        }
        if (!capture.SawInput)
        {
            log.Write("no key activity in matrix");
            throw new IOException("押下情報が届きません。VIA のキーテスターで Test Matrix を有効にし、キーが反応するか確認してください。");
        }
        log.Write("detection deadline exceeded");
        throw new IOException("キーの押下と解放を確認できませんでした。キーから手を離して、もう一度お試しください。");
    }
}
