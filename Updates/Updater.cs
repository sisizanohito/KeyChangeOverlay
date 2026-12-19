using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

static class Updater
{
    const string Repo = "sisizanohito/KeyChangeOverlay";
    const string Exe = "KeyChangeOverlay.exe";
    const string Prefix = ".kco-update-";
    const int Limit = 32 * 1024 * 1024;
    internal static readonly string[] Files = ["KeyChangeOverlay.dll", "KeyChangeOverlay.deps.json",
        "KeyChangeOverlay.runtimeconfig.json", Exe];
    static readonly HttpClient Client = new() {
        Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = Limit,
        DefaultRequestHeaders = { { "User-Agent", "KeyChangeOverlay" } }
    };
    static readonly Version Current = Assembly.GetExecutingAssembly().GetName().Version!;
    internal record Release(Version Version, string Url, string Digest, string Notes);

    internal static Release? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        if (!Regex.IsMatch(tag, @"\Av[0-9]+\.[0-9]+\.[0-9]+\z") ||
            !Version.TryParse(tag[1..], out var version)) throw new InvalidDataException("バージョン形式が不正です。");
        if (version <= Current) return null;
        string name = $"KeyChangeOverlay-{version}-win-x64.zip";
        string url = $"https://github.com/{Repo}/releases/download/{tag}/{name}";
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() == name &&
                asset.GetProperty("browser_download_url").GetString() == url &&
                asset.TryGetProperty("digest", out var hash) && hash.GetString() is string digest &&
                Regex.IsMatch(digest, @"\Asha256:[a-fA-F0-9]{64}\z"))
                return new(version, url, digest[7..], root.TryGetProperty("body", out var notes) ? notes.GetString() ?? "" : "");
        }
        throw new InvalidDataException("更新用 ZIP または SHA-256 が見つかりません。");
    }

    internal static void Extract(byte[] data, Release release, string stage)
    {
        if (!Convert.ToHexString(SHA256.HashData(data)).Equals(release.Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("ZIP の SHA-256 が一致しません。");
        using var zip = new ZipArchive(new MemoryStream(data));
        if (zip.Entries.Count != Files.Length || zip.Entries.Any(e => e.Length is <= 0 or > Limit))
            throw new InvalidDataException("ZIP の構成が不正です。");
        foreach (string file in Files)
        {
            var entry = zip.GetEntry(file) ?? throw new InvalidDataException(file + " がありません。");
            entry.ExtractToFile(Path.Combine(stage, file));
        }
        var assembly = AssemblyName.GetAssemblyName(Path.Combine(stage, Files[0]));
        if (assembly.Name != "KeyChangeOverlay" || assembly.Version?.ToString(3) != release.Version.ToString(3))
            throw new InvalidDataException("配布ファイルのバージョンが一致しません。");
    }

    static Process Start(string dir, params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(dir, Exe)) { WorkingDirectory = dir };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("起動できませんでした。");
    }

    internal static void Replace(string dir, string stage, Action restart)
    {
        string backup = Directory.CreateDirectory(Path.Combine(stage, "backup")).FullName;
        int count = 0;
        try
        {
            foreach (string file in Files)
            {
                string target = Path.Combine(dir, file);
                File.Move(target, Path.Combine(backup, file));
                count++;
                File.Copy(Path.Combine(stage, file), target);
            }
            restart();
        }
        catch
        {
            foreach (string file in Files.Take(count).Reverse())
                File.Move(Path.Combine(backup, file), Path.Combine(dir, file), true);
            throw;
        }
    }

    // Run the verified new executable from the staging folder while replacing the installed copy.
    public static int Apply(int pid)
    {
        var stage = new DirectoryInfo(AppContext.BaseDirectory);
        if (!stage.Name.StartsWith(Prefix) || !Guid.TryParseExact(stage.Name[Prefix.Length..], "N", out _) ||
            stage.Parent is null) return 1;
        string dir = stage.Parent.FullName;
        try
        {
            try
            {
                using var parent = Process.GetProcessById(pid);
                if (!parent.WaitForExit(30000)) throw new TimeoutException("終了待ちがタイムアウトしました。");
            }
            catch (ArgumentException) { /* Already exited. */ }
            Replace(dir, stage.FullName, () => {
                using var child = Start(dir, "--updated", stage.Name, Environment.ProcessId.ToString());
                if (child.WaitForExit(3000)) throw new IOException("新版が起動直後に終了しました。");
            });
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"更新できませんでした。\n{ex.Message}\n退避先を確認してください。\n{stage.FullName}", "KeyChangeOverlay");
            return 1;
        }
    }

    static void Cleanup(string stage)
    {
        try
        {
            string backup = Path.Combine(stage, "backup");
            foreach (string file in Files)
            {
                File.Delete(Path.Combine(stage, file));
                if (Directory.Exists(backup)) File.Delete(Path.Combine(backup, file));
            }
            if (Directory.Exists(backup)) Directory.Delete(backup);
            Directory.Delete(stage);
        }
        catch (Exception ex) { CrashLog.Event("update cleanup: " + ex.Message); }
    }

    public static void Attach(Forms.ContextMenuStrip menu, Func<bool> editing, Action quit)
    {
        string flag = Path.Combine(Profile.StoreDirectory, "disable-auto-update");
        var check = menu.Items.Add("更新を確認…");
        var auto = new Forms.ToolStripMenuItem("自動で更新を確認") { Checked = !File.Exists(flag) };
        menu.Items.Add(auto);
        auto.Click += (_, _) => {
            try
            {
                Directory.CreateDirectory(Profile.StoreDirectory);
                if (auto.Checked) File.WriteAllText(flag, ""); else File.Delete(flag);
                auto.Checked = !auto.Checked;
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "設定を保存できません"); }
        };
        async Task Check(bool manual)
        {
            if (!check.Enabled || (!manual && (!auto.Checked || editing()))) return;
            check.Enabled = false;
            bool installing = false;
            string? stage = null;
            try
            {
                var release = await Task.Run(async () => Parse(await Client.GetStringAsync(
                    $"https://api.github.com/repos/{Repo}/releases/latest")));
                if (release == null)
                {
                    if (manual) MessageBox.Show($"v{Current.ToString(3)} は最新版です。", "KeyChangeOverlay");
                    return;
                }
                if (!manual && (!auto.Checked || editing())) return;
                var install = new Forms.TaskDialogButton("今すぐ更新");
                var later = new Forms.TaskDialogButton("あとで");
                var page = new Forms.TaskDialogPage {
                    Caption = "KeyChangeOverlay", Heading = $"v{Current.ToString(3)} → v{release.Version}",
                    Text = "更新後にアプリを再起動します。\n\n" + release.Notes[..Math.Min(1200, release.Notes.Length)],
                    Buttons = { install, later }, DefaultButton = later, AllowCancel = true
                };
                if (Forms.TaskDialog.ShowDialog(page) != install) return;
                installing = true;
                if (editing()) throw new IOException("設定画面を閉じてからもう一度更新してください。");
                string dir = AppContext.BaseDirectory;
                if (!Environment.ProcessPath!.Equals(Path.Combine(dir, Exe), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("配布版の KeyChangeOverlay.exe から起動してください。");
                check.Text = "更新をダウンロード中…";
                stage = Directory.CreateDirectory(Path.Combine(dir, Prefix + Guid.NewGuid().ToString("N"))).FullName;
                await Task.Run(async () => Extract(await Client.GetByteArrayAsync(release.Url), release, stage));
                if (editing()) throw new IOException("設定画面を閉じてからもう一度更新してください。");
                using var helper = Start(stage, "--apply-update", Environment.ProcessId.ToString());
                stage = null;
                quit();
            }
            catch (Exception ex)
            {
                CrashLog.Event("update: " + ex.Message);
                if (manual || installing)
                    MessageBox.Show(ex.Message, "更新できませんでした");
            }
            finally
            {
                if (stage != null) Cleanup(stage);
                check.Text = "更新を確認…";
                check.Enabled = true;
            }
        }
        check.Click += async (_, _) => await Check(true);
        if (Environment.GetCommandLineArgs() is [_, "--updated", var name, var parent] &&
            name.StartsWith(Prefix) && Guid.TryParseExact(name[Prefix.Length..], "N", out _) &&
            int.TryParse(parent, out int pid))
        {
            _ = Task.Run(() => {
                try
                {
                    using var helper = Process.GetProcessById(pid);
                    if (!helper.WaitForExit(30000) || helper.ExitCode != 0) return;
                }
                catch (ArgumentException) { /* Helper already exited. */ }
                Cleanup(Path.Combine(AppContext.BaseDirectory, name));
            });
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        timer.Tick += async (_, _) => {
            timer.Interval = TimeSpan.FromDays(1);
            await Check(false);
        };
        timer.Start();
    }
}
