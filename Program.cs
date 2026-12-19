using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Keys = System.Windows.Forms.Keys;

static class Program
{
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

    static System.Drawing.Bitmap ThemeIcon(Palette theme)
    {
        var icon = new System.Drawing.Bitmap(16,16);
        using var canvas = System.Drawing.Graphics.FromImage(icon);
        void Fill(string hex, int x, int y, int width, int height)
        {
            using var brush = new System.Drawing.SolidBrush(System.Drawing.ColorTranslator.FromHtml(hex));
            canvas.FillRectangle(brush,x,y,width,height);
        }
        Fill(theme.Window,1,1,14,14);
        Fill(theme.Panel,1,5,14,10);
        Fill(theme.Key,2,7,5,6);
        Fill(theme.Hex,8,7,6,6);
        canvas.DrawRectangle(System.Drawing.Pens.Gray,0,0,15,15);
        return icon;
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--apply-update", var pid]) return Updater.Apply(int.Parse(pid));
        if (args is ["--check-update"]) return UpdateChecks.Run();
        if (!args.Any(a => a is "--check" or "--check-window" or "--check-displays" or "--scan"))
            CrashLog.Start();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => {
            if (e.ExceptionObject is Exception error) CrashLog.Write(error);
        };
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => CrashLog.Write(e.Exception, "WPF");
        Palette.Load();
        if (args.Contains("--check")) return Checks.Run();
        if (args.Contains("--check-displays")) return Checks.Displays();
        if (args.Contains("--check-window")) return Checks.WindowChanges(app);
        if (args.Contains("--scan"))
        {
            foreach (var d in Receiver.Scan()) Console.WriteLine(d);
            return 0;
        }
        using var mutex = new Mutex(true, "KeyChangeOverlay.Session", out bool first);
        if (!first)
        {
            CrashLog.Event("already running, duplicate instance exiting");
            return 0;
        }
        _ = Task.Run(CrashLog.LastWindowsFault);
        CrashLog.Event("initializing settings");
        Forms.Application.EnableVisualStyles();
        var setup = new Setup();
        using var window = new OverlayGroup();
        using var menu = new Forms.ContextMenuStrip();
        using var iconStream = Application.GetResourceStream(new Uri("UI/Layer.ico", UriKind.Relative)).Stream;
        using var icon = new System.Drawing.Icon(iconStream, 32, 32);
        using var tray = new Forms.NotifyIcon {
            Icon = icon, Text = "KeyChangeOverlay",
            ContextMenuStrip = menu, Visible = true
        };
        var status = menu.Items.Add("キーボードを検索中");
        status.Enabled = false;
        Device[] devices = [];
        Device? active = null;
        CancellationTokenSource session = new();
        Layout? current = null;
        KeyFeedback? feedback = null;
        LayerBindings bindings = new();
        int previewLayer = 0;
        bool preview = false, visible = false;
        long until = 0, nextSync = 0;
        bool quitting = false, scanning = false, initial = true;

        void Reset()
        {
            session.Cancel();
            session.Dispose();
            session = new();
            active = null;
            current = null;
            feedback = null;
            bindings = new();
            visible = preview = false;
            window.Hide();
        }

        async void Run(Device device, Profile profile, Layout? ready)
        {
            Reset();
            active = device;
            setup.Dismiss();
            var token = session.Token;
            bindings = profile.Bindings();
            previewLayer = profile.Layer;
            bool alt = bindings.For(previewLayer) == LayerBindings.RightAlt;
            current = ready;
            nextSync = ready == null ? 0 : Environment.TickCount64 + 60000;
            status.Text = device.Product;
            var def = ViaDefinition.Parse(profile.Definition, device.Id);
            feedback = new KeyFeedback(def.Columns, bindings);
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (profile.Saved != null)
                        current = Layout.Create(def, null, profile.Saved, profile.Layer, alt, profile.Labels);
                    if (current != null) bindings.ReadModes(current, def.Columns);
                    if (!bindings.HasMatrix && profile.Saved != null) return;
                    using var file = Receiver.Open(device);
                    if (bindings.HasMatrix)
                    {
                        var version = await Receiver.TryVersion(file, token);
                        token.ThrowIfCancellationRequested();
                        bindings.Protocol = version;
                        if (current != null) bindings.ReadModes(current, def.Columns);
                    }
                    async Task Poll()
                    {
                        if (!bindings.HasMatrix) return;
                        var report = await Receiver.Matrix(file, token);
                        token.ThrowIfCancellationRequested();
                        int layer = bindings.VisibleLayer(report, null);
                        if (current != null && (layer >= 0 || preview))
                            feedback!.Sample(current, report, Environment.TickCount64);
                        else feedback!.Clear();
                    }
                    while (!token.IsCancellationRequested)
                    {
                        if (profile.Saved == null && Environment.TickCount64 >= nextSync && !bindings.AnyHeld)
                        {
                            status.Text = "本体から読み込み中…";
                            var map = await Receiver.Keymap(file, def.Size, token, bindings.HasMatrix ? Poll : null);
                            token.ThrowIfCancellationRequested();
                            current = Layout.Create(def, map, null, profile.Layer, alt, profile.Labels);
                            bindings.ReadModes(current, def.Columns);
                            nextSync = Environment.TickCount64 + 60000;
                            if (visible)
                            {
                                int showing = ActiveLayer();
                                if (showing < 0 && preview) showing = previewLayer;
                                if (showing >= 0 && showing < map.Length)
                                {
                                    current = current.ShowLayer(showing, false, preview, bindings.DisplayPinned);
                                    window.Display(current);
                                }
                            }
                        }
                        await Poll();
                        token.ThrowIfCancellationRequested();
                        status.Text = $"{def.Name}   ·   切り替えキー {bindings.Count} 件";
                        await Task.Delay(!bindings.HasMatrix ? 250 : visible || preview || bindings.HasToggles || bindings.DisplayBit.HasValue ? 10 : 35, token);
                    }
                }
                catch (Exception) when (token.IsCancellationRequested) { return; }
                catch (Exception)
                {
                    bindings.ClearState();
                    feedback?.Clear();
                    status.Text = "通信できません。設定を確認してください";
                    await Task.Delay(2500);
                }
            }
        }

        int ActiveLayer()
        {
            return bindings.VisibleLayer([], bindings.HasAlt && GetAsyncKeyState((int)Keys.RMenu) < 0);
        }

        void Configure(Device? preferred)
        {
            Reset();
            status.Text = "キーボードを設定";
            setup.Populate(devices, preferred);
            setup.Show();
            setup.WindowState = WindowState.Normal;
            setup.Activate();
        }

        void Activate(Device device)
        {
            try
            {
                if (Profile.Find(device) is Profile p) { Run(device, p, null); return; }
            }
            catch (Exception) { /* Offer setup again for an unreadable profile. */ }
            Configure(device);
        }

        async void Scan(bool force)
        {
            if (scanning) return;
            scanning = true;
            try
            {
                var found = await Task.Run(() => Receiver.Scan().OrderBy(d => d.Path).ToArray());
                if (quitting || (!force && !initial && devices.SequenceEqual(found))) return;
                var added = found.Except(devices).FirstOrDefault();
                devices = found;
                if (force || (initial && args.Contains("--settings")) || (setup.IsVisible && !initial && added == null))
                    Configure(added ?? setup.Selected);
                else if (added != null) Activate(added);
                else if (active == null || !found.Contains(active))
                {
                    if (found.Length > 0) Activate(found[0]);
                    else if (initial && !args.Contains("--startup")) Configure(null);
                    else { Reset(); status.Text = "接続待ち"; }
                }
                initial = false;
            }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { scanning = false; }
        }

        setup.Search = () => Scan(true);
        PlacementEditor? editor = null;
        void EditPlacement()
        {
            if (setup.IsVisible)
            {
                setup.DisplayTab.IsChecked = true;
                setup.WindowState = WindowState.Normal;
                setup.Activate();
                return;
            }
            if (editor != null) { editor.Activate(); return; }
            editor = new PlacementEditor(window.Settings, () => current ?? setup.CurrentLayout);
            editor.Saved = options => {
                window.Settings = options;
                if (current != null && visible) window.Display(current);
            };
            editor.Closed += (_, _) => editor = null;
            editor.Show();
        }
        setup.PlacementSaved = options => window.Settings = options;
        setup.Completed = Run;
        setup.IsVisibleChanged += (_, _) => {
            if (!setup.IsVisible && !quitting && active == null && setup.Selected is Device d)
            {
                try { if (Profile.Find(d) is Profile p) Run(d, p, null); }
                catch (Exception) { status.Text = "設定を確認してください"; }
            }
        };
        tray.DoubleClick += (_, _) => Configure(active);
        menu.Items.Add("キーボードを設定…", null, (_, _) => Configure(active));
        menu.Items.Add("表示位置とサイズ…", null, (_, _) => EditPlacement());
        var themes = new Forms.ToolStripMenuItem("テーマカラー");
        ((Forms.ToolStripDropDownMenu)themes.DropDown).ShowCheckMargin = true;
        foreach (var choice in Palette.Choices)
        {
            var iconImage = ThemeIcon(choice);
            var item = themes.DropDownItems.Add(choice.Name,iconImage,(_,_) => setup.SelectTheme(choice));
            item.Disposed += (_,_) => iconImage.Dispose();
        }
        var custom = new Forms.ToolStripMenuItem("カスタム",null,(_,_) => {
            if (Palette.Custom is Palette savedTheme) setup.SelectTheme(savedTheme);
        });
        themes.DropDownItems.Add(custom);
        Palette? customIconTheme = null;
        custom.Disposed += (_,_) => custom.Image?.Dispose();
        themes.DropDownOpening += (_,_) => {
            for (int i = 0; i < Palette.Choices.Length; i++)
                ((Forms.ToolStripMenuItem)themes.DropDownItems[i]).Checked = Palette.Choices[i] == Palette.Current;
            custom.Visible = Palette.Custom != null;
            custom.Checked = Palette.Current == Palette.Custom;
            if (Palette.Custom != customIconTheme)
            {
                var oldImage = custom.Image;
                customIconTheme = Palette.Custom;
                custom.Image = customIconTheme == null ? null : ThemeIcon(customIconTheme);
                oldImage?.Dispose();
            }
        };
        menu.Items.Add(themes);
        menu.Items.Add("キー割り当てを再取得", null, (_, _) => nextSync = 0);
        var toggles = new Forms.ToolStripMenuItem("現在のレイヤーを補正");
        menu.Items.Add(toggles);
        menu.Opening += (_, _) => {
            var previous = toggles.DropDownItems.Cast<Forms.ToolStripItem>().ToArray();
            toggles.DropDownItems.Clear();
            foreach (var old in previous) old.Dispose();
            var sessionBindings = bindings;
            foreach (int layer in sessionBindings.ToggleLayers())
            {
                var item = new Forms.ToolStripMenuItem($"レイヤー {layer}");
                item.Checked = sessionBindings.IsLatched(layer);
                item.Click += (_, _) => sessionBindings.Flip(layer);
                toggles.DropDownItems.Add(item);
            }
            toggles.Enabled = toggles.DropDownItems.Count > 0;
            toggles.DropDownItems.Add("すべて解除", null, (_, _) => sessionBindings.ClearToggles());
        };
        menu.Items.Add("4 秒間プレビュー", null, (_, _) => {
            if (current == null) Configure(active);
            else { preview = true; until = Environment.TickCount64 + 4000; }
        });
        menu.Items.Add("ログの場所を開く", null, (_, _) => {
            CrashLog.Event("open logs");
            if (CrashLog.Folder is not string folder)
            {
                MessageBox.Show("ログを保存できません。ローカル アプリ データと一時フォルダーの空き容量、書き込み権限を確認してください。", "KeyChangeOverlay");
                return;
            }
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true }); }
            catch (Exception) { MessageBox.Show($"ログの保存先を開けませんでした。\n{folder}", "KeyChangeOverlay"); }
        });
        void Quit() { CrashLog.Event("exit requested"); quitting = true; app.Shutdown(); }
        WindowsStartup.Attach(menu);
        Updater.Attach(menu, () => setup.IsVisible || editor != null, Quit);
        menu.Items.Add("終了", null, (_, _) => Quit());
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        long nextScan = 0;
        timer.Tick += (_, _) => {
            long now = Environment.TickCount64;
            if (now >= nextScan) { nextScan = now + 2500; Scan(false); window.Reposition(); }
            if (current == null) return;
            int layer = ActiveLayer();
            if (now >= until || layer >= 0) preview = false;
            if (preview) layer = previewLayer;
            if (layer < 0 || layer >= current.Layers.Length)
            {
                if (visible) { window.Hide(); feedback?.Clear(); visible = false; }
                return;
            }
            bool alt = !bindings.HasMatrix && bindings.HasAlt;
            var target = current.ShowLayer(layer, alt, preview, bindings.DisplayPinned);
            if (!visible || target != current)
            {
                current = target;
                window.Display(current);
                visible = true;
            }
            if (feedback == null) return;
            if (alt) feedback.SampleWindows(current, now);
            window.Highlight(feedback, now);
        };
        timer.Start();
        if (args.Contains("--display-settings")) app.Startup += (_,_) => EditPlacement();
        CrashLog.Event("ready");
        int result = app.Run();
        CrashLog.Event($"application exited code={result}");
        session.Cancel();
        session.Dispose();
        return result;
    }
}
