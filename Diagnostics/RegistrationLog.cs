using System;
using System.IO;

internal sealed class RegistrationLog
{
    static readonly object gate = new();
    internal static string DirectoryPath => Path.Combine(Profile.StoreDirectory, "Logs");
    internal static string FileName => Path.Combine(DirectoryPath, "registration.log");
    readonly string id = Guid.NewGuid().ToString("N")[..8];
    readonly long started = Environment.TickCount64;

    internal RegistrationLog(uint deviceId, bool display, int layer)
    {
        Write($"start vid={deviceId >> 16:X4} pid={deviceId & 65535:X4} " +
              (display ? "display" : $"layer={layer}"));
    }

    // Only application-defined events and numeric error codes. Exception
    // messages may contain device paths or other identifying information.
    internal void Write(string status, Exception? error = null)
    {
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                var file = new FileInfo(FileName);
                if (file.Exists && file.Length >= 512 * 1024)
                    File.Move(FileName, FileName + ".1", true);
                if (error != null) status += $" {error.GetType().Name} HRESULT=0x{error.HResult:X8}";
                File.AppendAllText(FileName, $"{DateTimeOffset.Now:O} {id} +{Environment.TickCount64 - started}ms {status}{Environment.NewLine}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Diagnostics must not prevent registration.
            }
        }
    }
}
