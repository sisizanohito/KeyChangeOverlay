using System;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

internal static class CrashLog
{
    static readonly object gate = new();
    internal static string? Folder { get; private set; }
    static bool enabled;

    internal static void Start()
    {
        enabled = true;
        Folder = null;
        Event($"start Windows {Environment.OSVersion.Version} .NET {Environment.Version} build={typeof(CrashLog).Module.ModuleVersionId:N}");
    }

    // A native fault may terminate the process before .NET can log it.
    // Read only this executable's most recent Application Error in the last week.
    internal static void LastWindowsFault()
    {
        try
        {
            const string query = "*[System[Provider[@Name='Application Error'] and EventID=1000 and " +
                "TimeCreated[timediff(@SystemTime) <= 604800000]] and EventData[Data='KeyChangeOverlay.exe']]";
            using var reader = new EventLogReader(new EventLogQuery("Application", PathType.LogName, query)
                { ReverseDirection = true });
            using var fault = reader.ReadEvent();
            if (fault == null) { Event("no matching Windows application fault in last 7 days"); return; }
            var summary = FaultSummary(fault.ToXml());
            if (summary != null) Event($"previous Windows fault time={fault.TimeCreated:O} {summary}");
        }
        catch (Exception ex) { Event($"Windows fault lookup unavailable {ex.GetType().Name}"); }
    }

    internal static string? FaultSummary(string xml)
    {
        var data = XElement.Parse(xml).Descendants().Where(x => x.Name.LocalName == "Data").ToArray();
        string Field(string name) => data.FirstOrDefault(x => (string?)x.Attribute("Name") == name)?.Value ?? "";
        if (!string.Equals(Field("AppName"), "KeyChangeOverlay.exe", StringComparison.OrdinalIgnoreCase)) return null;
        string module = Path.GetFileName(Field("ModuleName"));
        string code = Field("ExceptionCode");
        if (code.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) code = code[2..];
        if (code.Length != 8 || !code.All(char.IsAsciiHexDigit)) code = "unknown";
        return $"module={module} exception={code}";
    }

    internal static void Event(string message)
    {
        if (!enabled) return;
        lock (gate)
        {
            string entry = $"{DateTimeOffset.Now:O} pid={Environment.ProcessId} {message}{Environment.NewLine}";
            if (Folder != null && Append(Folder, entry)) return;
            try
            {
                var folder = RegistrationLog.DirectoryPath;
                if (!Append(folder, entry))
                {
                    folder = Path.Combine(Path.GetTempPath(), "KeyChangeOverlay", "Logs");
                    if (!Append(folder, entry)) { Folder = null; return; }
                }
                Folder = folder;
            }
            catch (Exception) { Folder = null; }
        }
    }

    static bool Append(string folder, string entry)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "crash.log");
            if (File.Exists(path) && new FileInfo(path).Length >= 512 * 1024)
                File.Move(path, path + ".1", true);
            File.AppendAllText(path, entry);
            return true;
        }
        catch (Exception) { return false; }
    }

    internal static void Write(Exception error, string source = "unhandled")
    {
        Event($"{source} {error.GetType().FullName} HRESULT=0x{error.HResult:X8}");
        try
        {
            var entry = new StringBuilder();
            // Omit exception messages, argument values and source paths.
            for (Exception? ex = error; ex != null; ex = ex.InnerException)
            {
                entry.AppendLine($"{ex.GetType().FullName} HRESULT=0x{ex.HResult:X8}");
                foreach (var frame in new StackTrace(ex, false).GetFrames().Take(32))
                {
                    var method = frame.GetMethod();
                    entry.AppendLine($"  {method?.DeclaringType?.FullName}.{method?.Name} IL+{frame.GetILOffset()}");
                }
            }
            Event(entry.ToString().TrimEnd());
        }
        catch (Exception) { /* Preserve the original unhandled exception. */ }
    }
}
