using System;
using System.IO;
using System.Net.Http;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Media;

static class Checks
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessageW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    public static int WindowChanges(Application app)
    {
        Profile.StoreDirectory = Path.Combine(Path.GetTempPath(), "KeyChangeOverlay-Tests", Guid.NewGuid().ToString());
        CrashLog.Start();
        app.Startup += async (_, _) =>
        {
            var ui = new Setup { ShowInTaskbar = false };
            ui.Preview.Child = Overlay.Board(PlacementPanel.Example(), System.Windows.Forms.Keys.None, true);
            ui.Empty.Visibility = Visibility.Collapsed;
            // Exercise the reported client sizes even on smaller displays.
            foreach (var size in new[] { new Size(910,773), new Size(910,774), new Size(3072,1657), new Size(910,773) })
            {
                ui.Root.Measure(size);
                ui.Root.Arrange(new Rect(size));
                ui.Root.UpdateLayout();
                var actual = ui.Root.RenderSize;
                if (Math.Abs(actual.Width-size.Width) > 1 || Math.Abs(actual.Height-size.Height) > 1)
                    throw new Exception($"Unexpected settings layout size {actual}, requested {size}");
                var frame = new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);
                frame.Render(ui.Root);
            }
            Console.WriteLine("910x773, 910x774, 3072x1657 and restore rendered OK");
            ui.Show();
            async Task Settle() => await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await Settle();
            ui.Width = 924;
            for (int i = 0; i < 12; i++)
            {
                ui.Height = 810 + i % 2;
                await Settle();
            }
            await Task.Delay(300);
            await Settle();
            if (ui.Preview.MaxHeight != Math.Clamp(ui.Root.ActualHeight - 600, 160, 420))
                throw new Exception("Preview size did not settle");
            foreach (bool display in new[] { false, true })
            {
                if (display) ui.DisplayTab.IsChecked = true;
                foreach (var size in new[] { (660,490), (924,810), (710,565) })
                {
                    ui.Width = size.Item1;
                    ui.Height = size.Item2;
                    await Settle();
                    var combo = ui.ThemeList;
                    var toggle = (System.Windows.Controls.Primitives.ToggleButton)combo.Template.FindName("Toggle",combo);
                    foreach (double x in new[] { 25d, combo.ActualWidth - 18 })
                    {
                        var point = new Point(x, combo.ActualHeight / 2);
                        var screen = combo.PointToScreen(point);
                        int packed = ((int)screen.Y << 16) | ((int)screen.X & 0xffff);
                        var hwnd = new System.Windows.Interop.WindowInteropHelper(ui).Handle;
                        // WM_NCHITTEST must return HTCLIENT for both the label and the arrow.
                        if (SendMessageW(hwnd, 0x84, IntPtr.Zero, packed) != 1 ||
                            ui.InputHitTest(combo.TranslatePoint(point,ui)) is not DependencyObject hit ||
                            !(hit == toggle || toggle.IsAncestorOf(hit)))
                            throw new Exception("Theme dropdown is not clickable");
                    }
                    var peer = new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(toggle);
                    ((System.Windows.Automation.Provider.IToggleProvider)peer).Toggle();
                    await Settle();
                    var popup = (System.Windows.Controls.Primitives.Popup)combo.Template.FindName("PART_Popup",combo);
                    if (!combo.IsDropDownOpen || !popup.IsOpen || !popup.Child.IsVisible) throw new Exception("Theme popup did not open");
                    combo.SelectedIndex = (combo.SelectedIndex + 1) % Palette.Choices.Length;
                    if (Palette.Current != combo.SelectedItem as Palette) throw new Exception("Theme selection failed");
                    combo.IsDropDownOpen = false;
                    ui.WindowState = WindowState.Maximized;
                    await Settle();
                    if (ui.WindowState != WindowState.Maximized) throw new Exception("Maximize failed");
                    ui.WindowState = WindowState.Normal;
                    await Settle();
                    if (ui.WindowState != WindowState.Normal) throw new Exception("Restore failed");
                }
            }
            ui.Hide();
            var events = File.ReadAllText(Path.Combine(RegistrationLog.DirectoryPath, "crash.log"));
            foreach (var tag in new[] { "start Windows", "settings resize", "settings settled", "settings render=SoftwareOnly", "settings state=Maximized",
                "settings state=Normal", "theme dropdown opened", "applying theme", "settings hidden" })
                if (!events.Contains(tag)) throw new Exception($"Missing log event: {tag}");
            Console.WriteLine("Theme dropdown, resize, maximize and restore OK");
            app.Shutdown();
        };
        return app.Run();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr handle, out NativeRect rect);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct NativeRect { public int Left, Top, Right, Bottom; }

    public static int Displays()
    {
        var connected = DisplayTarget.Connected();
        if (connected.Length == 0) return 1;
        var data = PlacementPanel.Example();
        using var group = new OverlayGroup();
        foreach (var settings in new[]{ new Placement("all"), new Placement(connected.Last().Id,1,0),
                                        new Placement("all",0,1), new Placement("missing",.5,.5) })
        {
            group.Settings = settings;
            group.Display(data);
            var windows = Application.Current.Windows.OfType<Overlay>().Where(w => w.IsVisible).ToArray();
            var targets = settings.Resolve(connected);
            if (windows.Length != targets.Length) return 2;
            foreach (var target in targets)
            {
                bool found = false;
                foreach (var window in windows)
                {
                    var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                    if (!GetWindowRect(handle,out var r)) return 3;
                    var area = System.Drawing.Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);
                    if (!target.Area.Contains(area) || area.Width < 100) continue;
                    var expected = settings.Frame(target.Area,new Size(828,326),VisualTreeHelper.GetDpi(window).DpiScaleX);
                    if (Math.Abs(area.Left - expected.Left)>3 || Math.Abs(area.Top - expected.Top)>5)
                    {
                        Console.WriteLine($"Unexpected {area} vs {expected}");
                        return 4;
                    }
                    Console.WriteLine($"{target.Name} {area}");
                    found = true;
                }
                if (!found) return 5;
            }
            group.Hide();
        }
        return 0;
    }
    static void Snapshot(Setup ui, string name, int width = 924, int height = 810)
        => Snapshot(ui.Root,name,width,height);

    static void Snapshot(TriggerDialog dialog, string name)
    {
        if (!Environment.GetCommandLineArgs().Contains("--render")) return;
        double width = Math.Min(dialog.Width, dialog.MaxWidth);
        dialog.Root.Measure(new Size(width, double.PositiveInfinity));
        Snapshot(dialog.Root, name, (int)width, (int)Math.Ceiling(dialog.Root.DesiredSize.Height));
    }

    static void Snapshot(FrameworkElement root, string name, int width, int height)
    {
        if (!Environment.GetCommandLineArgs().Contains("--render")) return;
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0,0,width,height));
        root.UpdateLayout();
        var image = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        image.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        Directory.CreateDirectory("obj/previews");
        using var file = File.Create(Path.Combine("obj/previews",name + ".png"));
        png.Save(file);
    }
    sealed class CatalogHandler(string json) : HttpMessageHandler
    {
        internal readonly System.Collections.Generic.List<string> Paths = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken token)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage
            {
                Content = new StringContent(Paths.Count == 1 ? "<!doctype html>" : json)
            });
        }
    }

    public static int Run()
    {
        const string json = """
        {"name":"Test","vendorId":"0x1234","productId":"0x0001","matrix":{"rows":2,"cols":2},
         "layouts":{"keymap":[[{"w":1.5},"1,1",{"x":0.25},"0,0"],["1,0","0,1"]]}}
        """;
        const string saved = """{"layers":[["KC_A","KC_B","KC_C","KC_D"],["KC_TRNS","KC_NO","KC_UP","KC_RGHT"]]}""";
        void Check(bool ok) { if (!ok) throw new Exception("check failed"); }
        const string fault = """
            <Event><EventData><Data Name="AppName">KeyChangeOverlay.exe</Data>
            <Data Name="ModuleName">C:\private\example.dll</Data><Data Name="ExceptionCode">c0000005</Data>
            <Data Name="AppPath">private path</Data></EventData></Event>
            """;
        Check(CrashLog.FaultSummary(fault) == "module=example.dll exception=c0000005");
        Check(CrashLog.FaultSummary(fault.Replace("KeyChangeOverlay.exe","other.exe")) == null);
        // Simulate a driver that ignores cancellation, then retry successfully.
        var stalled = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var first = Receiver.RunCapture((_, _) => stalled.Task, default, 100);
            first.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            Check(false);
        }
        catch (OperationCanceledException) { }
        finally { stalled.SetResult(25); }
        Check(Receiver.RunCapture((ready, _) =>
        {
            ready();
            return Task.FromResult(24);
        }, default).GetAwaiter().GetResult() == 24);
        var d = ViaDefinition.Parse(json, 0x12340001);
        var names = ViaDefinition.Parse(json.Replace("\"matrix\"", """
            "customKeycodes":[{"name":"BATTERY STATUS","shortName":"BATT ST"},{"name":"Mode","shortName":" "}],"matrix"
            """),d.Id);
        ushort[][] map = [[15,4,5,6],[0x7f00,0x7f01,1,0x7f00]];
        var custom = Layout.Create(names,map,null,1,false);
        Check(custom.Assignment(1,0) == "BATT ST" && custom.Assignment(1,1) == "Mode");
        var alias = new System.Collections.Generic.Dictionary<string,string> { [custom.LabelKey(1,0)] = "電池残量" };
        var renamed = Layout.Create(names,map,null,1,false,alias);
        Check(renamed.Assignment(1,0) == "電池残量" && renamed.Assignment(0,0) == "L");
        Check(renamed.Assignment(1,3) == "BATT ST" && renamed.DefaultLabel(1,0) == "BATT ST");
        map[1][0] = 0x7f01;
        Check(Layout.Create(names,map,null,1,false,alias).Assignment(1,0) == "Mode");
        var fromFile = Layout.Create(names,null,saved.Replace("KC_UP","0x7F00").Replace("KC_RGHT","BATTERY STATUS"),1,false);
        Check(fromFile.Assignment(1,2) == "BATT ST" && fromFile.Assignment(1,3) == "BATT ST");
        var dialog = new LabelEditor(renamed,1,0);
        Check(dialog.Input.Text == "電池残量");
        Snapshot(dialog.Root,"edit-label",460,300);
        dialog.Close();
        var rainy = d with { Name = "Rainy 75", Id = 0x320f5088, Custom = new string[10] };
        var live = Layout.Create(rainy, [[0x0f,0,0,0],[0x7f0a,0,0,0]], null, 1, false);
        Check(live.Assignment(0,0) == "L" && live.Assignment(1,0) == "0x7F0A");
        var backup = Layout.Create(rainy, null, saved.Replace("KC_RGHT", "0x7f0a"), 1, false);
        Check(backup.Assignment(1,3) == "0x7f0a");
        var codes = Layout.Create(d, [[0xa8,0xa9,0x7827,0x7700],[0x5221,1,1,1]], null,1,false);
        Check(codes.Assignment(0,0) == "KC_MUTE" && codes.Assignment(0,1) == "KC_VOLU");
        Check(codes.Assignment(0,2) == "RGB_VAI" && codes.Assignment(0,3) == "0x7700");
        Check(codes.Assignment(1,0) == "MO(1)");
        Check((rainy with { Name = "GMMK Numpad" }).Decode(0x7f0a) == "0x7F0A");
        Check((rainy with { Custom = [..rainy.Custom, "Custom L"] }).Decode(0x7f0a) == "Custom L");
        const string catalog = """
        {"name":"Test","vendorProductId":305397761,"matrix":{"rows":2,"cols":2},
         "layouts":{"keys":[{"row":1,"col":0,"x":0.25,"y":0,"w":2,"h":1}]}}
        """;
        Check(ViaDefinition.Parse(catalog,d.Id).Rows[0][0].Index == 2);
        var device = new Device("test", d.Id, "Test");
        foreach (int? version in new int?[] { 10, 11, null })
        {
            var handler = new CatalogHandler(catalog);
            using var client = new HttpClient(handler);
            Check(Profile.Lookup(device, version, default, client).GetAwaiter().GetResult() == catalog);
            string v2 = $"/definitions/v2/{d.Id}.json", v3 = $"/definitions/v3/{d.Id}.json";
            Check(handler.Paths.SequenceEqual(version == 10 ? new[] { v2, v3 } : new[] { v3, v2 }));
        }
        Check(Profile.PathFor(device) != Profile.PathFor(device with { Product = "Alternate" }));
        Check(d.Rows[0][1].X == 1.75);
        foreach (var bad in new[] { saved, json.Replace("1234","1111") })
        {
            try { ViaDefinition.Parse(bad, d.Id); return 1; }
            catch (InvalidDataException) { }
        }
        var layout = Layout.Create(d, null, saved, 1, true);
        // With eight columns, mistaking the VIA 12 offset for data shifts every key down one row.
        var split = layout with { Rows = [[new Slot(1,1,0,0,1)], [new Slot(9,1,0,1,1)]] };
        foreach (int version in new[] { 11, 12 })
        {
            var unbound = new LayerBindings { Protocol = version };
            var sample = new KeyFeedback(8, unbound);
            sample.Sample(split, version == 12 ? [0,2,3,0,2,0] : [0,2,3,2,0], 100);
            Check(sample.Down(1,100) && !sample.Down(9,100));
            Check(KeyFeedback.KeyIndex(split,8,version == 12 ? 33 : 25,unbound) == 1);
        }
        var feedback = new KeyFeedback(d.Columns, 24);
        var v12 = new LayerBindings { Protocol = 12 };
        var capture = new KeyCapture(KeyFeedback.CaptureMask(split,8,v12));
        bool Feed(byte value, long now) => capture.Sample([0,2,3,0,value,0,99], now);
        Check(!Feed(2,0) && capture.Candidate == KeyCapture.ReleaseAll);
        Check(!Feed(0,35) && !Feed(0,70) && capture.Candidate == -1);
        Check(!Feed(2,105) && !Feed(0,140) && !Feed(0,175) && capture.Fraction < 0);
        Check(!capture.Sample([0,2,3,0,2,2,0],210) && capture.Candidate == KeyCapture.ReleaseAll);
        Check(!Feed(0,245) && !Feed(0,280) && !Feed(2,315) && !Feed(2,1120));
        Check(!Feed(0,1155) && Feed(0,1190) && capture.Candidate == 33);
        feedback.Sample(layout, [0,2,3,1,2], 100);
        Check(feedback.Down(0,100) && feedback.Down(3,100) && !feedback.Down(2,100));
        feedback.Sample(layout, [0,2,3,0,0], 130);
        Check(feedback.Down(3,190) && !feedback.Down(3,206));
        var wide = layout with { Layers = [["MO(1)", "B", "C", "D"], ["A","B","C","D"]] };
        Check(KeyFeedback.LayoutBit(wide,16,v12,0) == 40);
        Check(KeyFeedback.LayoutBit(wide,16,v12,1) == 41);
        Check(KeyFeedback.LayoutBit(wide,16,v12,5) == null);
        var detected = new LayerBindings(new() { [1] = 40 });
        detected.ReadModes(wide with { Layers = [["TG(1)", "B", "C", "D"], wide.Layers[1]] },16);
        Check(detected.FromVia(1) && detected.IsToggle(1));
        Check(detected.Active([0,2,3,0,0,1],null) == 1);
        Check(detected.Active([0,2,3,0,0,0],null) == 1);
        detected.ReadModes(wide,16);
        Check(detected.FromVia(1) && !detected.IsToggle(1) && !detected.IsLatched(1));
        // One physical key moves through a non-numeric sequence, including a lower target.
        const string routesJson = """
        {"layers":[["0x5202","MO(1)","KC_NO","KC_NO"],
                   ["TO(0)","KC_NO","KC_NO","KC_NO"],
                   ["TO(1)","MO(3)","KC_NO","KC_NO"],
                   ["KC_TRNS","KC_NO","KC_NO","KC_NO"]]}
        """;
        var routes = Layout.Create(d,null,routesJson,1,false);
        Check(d.Decode(0x5202) == "TO(2)" && routes.Code(0,0) == "TO(2)");
        var routed = new LayerBindings(new() { [2]=24,[1]=25 });
        routed.ReadModes(routes,2);
        Check(routed.FromVia(1) && routed.FromVia(2) && routed.HasToggles);
        foreach (int target in new[]{2,1,0})
        {
            Check(routed.VisibleLayer([0,2,3,1],null) == target);
            Check(routed.VisibleLayer([0,2,3,1],null) == target);
            Check(routed.VisibleLayer([0,2,3,0],null) == -1);
        }
        Check(routed.Active([0,2,3,2],null) == 1);
        Check(routed.Active([0,2,3,0],null) == -1);
        // TG stays on while a different MO is held. A transparent key falls through to L2.
        routes.Layers[0][0] = "TG(2)";
        routes.Layers[1][0] = "KC_TRNS";
        routes.Layers[2][0] = "KC_TRNS";
        routes.Layers[2][2] = "TG(1)";
        routed.Set(3,32);
        routed.ReadModes(routes,2);
        Check(routed.VisibleLayer([0,2,3,0,1],null) == -1);
        Check(routed.Active([0,2,3,1,0],null) == 2);
        Check(routed.Active([0,2,3,0,0],null) == 2);
        Check(routed.Active([0,2,3,2],null) == 3);
        routes.Layers[3][2] = "KC_TRNS";
        routed.ReadModes(routes,2);
        Check(routed.Active([0,2,3,2,1],null) == 3 && routed.IsLatched(1));
        Check(routed.Active([0,2,3,0,0],null) == 2);
        Check(routed.Active([0,2,3,1,0],null) == 1 && !routed.IsLatched(2));
        routed.ClearState();
        // The same switch is TG on L0 and MO on L2. Its release returns to L2.
        routes.Layers[2][0] = "MO(3)";
        routed.ReadModes(routes,2);
        Check(routed.Active([0,2,3,1,0],null) == 2);
        Check(routed.Active([0,2,3,0,0],null) == 2);
        Check(routed.Active([0,2,3,1,0],null) == 3);
        Check(routed.Active([0,2,3,0,0],null) == 2);
        var offset = new KeyFeedback(16,40);
        offset.Sample(wide, [0,2,3,0,0,5], 50);
        Check(offset.Down(0,50) && offset.Down(2,50) && !offset.Down(1,50));
        Check(layout.Assignment(1,0) == "KC_A" && layout.Assignment(1,1) == "—");
        var board = Overlay.Board(layout, layout.Triggers.Keys.First());
        board.Measure(new Size(900,600));
        Check(board.DesiredSize.Width > 0);
        Profile.StoreDirectory = Path.Combine(Path.GetTempPath(), "KeyChangeOverlay-Tests", Guid.NewGuid().ToString());
        CrashLog.Start();
        Check(CrashLog.Folder == RegistrationLog.DirectoryPath &&
            File.ReadAllText(Path.Combine(CrashLog.Folder, "crash.log")).Contains("start Windows"));
        var log = new RegistrationLog(0x12340001, false, 2);
        try { throw new InvalidOperationException("private-device-path"); }
        catch (Exception ex) { CrashLog.Write(ex); }
        string crash = File.ReadAllText(Path.Combine(RegistrationLog.DirectoryPath,"crash.log"));
        Check(crash.Contains("InvalidOperationException") && crash.Contains("Checks.Run") && !crash.Contains("private-device-path"));
        var testStore = Profile.StoreDirectory;
        string? previousTemp = Environment.GetEnvironmentVariable("TMP");
        string? previousTempDir = Environment.GetEnvironmentVariable("TEMP");
        try
        {
            Environment.SetEnvironmentVariable("TMP", testStore);
            Environment.SetEnvironmentVariable("TEMP", testStore);
            // A regular file cannot host a Logs subdirectory.
            Profile.StoreDirectory = Path.Combine(testStore, "Logs", "crash.log");
            CrashLog.Start();
            var fallback = Path.Combine(testStore, "KeyChangeOverlay", "Logs");
            Check(CrashLog.Folder == fallback && File.ReadAllText(Path.Combine(fallback,"crash.log")).Contains("start Windows"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TMP", previousTemp);
            Environment.SetEnvironmentVariable("TEMP", previousTempDir);
            Profile.StoreDirectory = testStore;
            CrashLog.Start();
        }
        log.Write("response timeout", new OperationCanceledException("private-device-path"));
        var trace = File.ReadAllText(RegistrationLog.FileName);
        Check(trace.Contains("vid=1234 pid=0001 layer=2") && trace.Contains("response timeout OperationCanceledException")
            && !trace.Contains("private-device-path"));
        using (var full = File.OpenWrite(RegistrationLog.FileName)) full.SetLength(512 * 1024);
        new RegistrationLog(0x12340001, true, 0);
        Check(File.Exists(RegistrationLog.FileName + ".1") && File.ReadAllText(RegistrationLog.FileName).Contains("display"));
        using (var locked = File.Open(RegistrationLog.FileName, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            log.Write("unavailable");
        var ui = new Setup();
        ui.Populate([], null);
        ui.Measure(new Size(760,740));
        Check(!ui.Save.IsEnabled && !ui.Browse.IsEnabled);
        Snapshot(ui,"empty");
        var systemTheme = Palette.Current;
        foreach (var theme in Palette.Choices)
        {
            ui.SelectTheme(theme);
            Check(Palette.Current == theme);
            if (File.Exists(Palette.FileName))
            {
                Palette.Load();
                Check(Palette.Current == theme);
            }
        }
        File.WriteAllText(Palette.FileName, "mint");
        Palette.Load();
        Check(Palette.Current.Id == "dark");
        var customTheme = Palette.CreateCustom("#FAFAFF","#EEEEFF","#CCCCFF","#5544BB");
        ui.SelectTheme(customTheme);
        Palette.Load();
        Check(Palette.Current == customTheme && ui.ThemeList.SelectedItem.Equals(customTheme));
        var colors = new ThemeEditor();
        Check(colors.Result == customTheme && colors.Commit.IsEnabled);
        Snapshot(colors.Root,"colors",430,465);
        if (Environment.GetCommandLineArgs().Contains("--render"))
        {
            var samples = new System.Windows.Controls.StackPanel { Background = ui.Background };
            foreach (var item in ui.ThemeList.Items)
                samples.Children.Add(new System.Windows.Controls.ContentControl {
                    Content = item, ContentTemplate = ui.ThemeList.ItemTemplate,
                    FontFamily = ui.FontFamily, FontSize = ui.FontSize, Foreground = ui.Foreground,
                    Margin = new Thickness(14,8,0,8)
                });
            Snapshot(samples,"theme-list",180,36 * samples.Children.Count);
        }
        ui.SelectTheme(Palette.Choices[1]);
        Palette.Load();
        Check(Palette.Custom == customTheme && Palette.Current.Id == "dark");
        File.WriteAllLines(Palette.FileName, ["custom","#ZZZZZZ","#111111","#222222","#333333"]);
        Palette.Load();
        Check(Palette.Custom == null && Palette.Current.Id == "white");
        File.WriteAllText(Palette.FileName, "unknown");
        Palette.Load();
        Check(Palette.Current == Palette.Choices[0]);
        ui.SelectTheme(Palette.Current);
        DisplayTarget[] screens = [
            new("side","左",new(-1440,-400,1440,2520),false),
            new("main","右",new(0,0,1920,1040),true)];
        var both = new Placement("all", .5, 1, 65, 85);
        Check(both.Resolve(screens).Length == 2 && new Placement("side").Resolve(screens).Single() == screens[0]);
        Check(new Placement("missing").Resolve(screens).Single() == screens[1]);
        foreach (var screen in screens)
            foreach (double pos in new[]{0,.5,.87,1})
                Check(screen.Area.Contains(new Placement("all",pos,1-pos,95).Frame(screen.Area,new Size(1100,430),1.5)));
        both.Save();
        Check(Placement.Load() == both);
        File.Delete(Path.Combine(Profile.StoreDirectory, "display.json"));
        var editor = new PlacementEditor(both, () => null);
        editor.Panel.Fill(both,screens);
        var panel = editor.Panel;
        panel.Measure(new Size(1500,800));
        panel.Arrange(new Rect(0,0,1500,800));
        panel.UpdateLayout();
        Check(Math.Abs(panel.Stage.Width / panel.Stage.Height - 1920d/1040) < .001);
        panel.Scale.Value = 37;
        Check(Math.Abs(panel.Mini.Width / panel.Stage.Width - .37) < .001);
        panel.Fill(new Placement("side",1,0,95),screens);
        Check(Math.Abs(panel.Stage.Width / panel.Stage.Height - 1440d/2520) < .001);
        Check(Math.Abs(panel.Mini.Width / panel.Stage.Width - 828*1.5/1440) < .001);
        Check(Math.Abs(System.Windows.Controls.Canvas.GetLeft(panel.Mini) + panel.Mini.Width - panel.Stage.Width*.98) < 1);
        panel.Fill(both,screens);
        Snapshot(editor.Root,"displays",670,661);
        editor.Close();
        var testDevice = device with { Product = "VIA Keyboard" };
        var p = new Profile(json,saved,1,-1);
        var switches = new LayerBindings();
        var popup = new TriggerDialog(device,layout,d.Columns,1,switches);
        Check(popup.Selection.Visibility == Visibility.Collapsed);
        Snapshot(popup,"register");
        popup.Progress(-1,0);
        popup.Progress(24,.5);
        Check(!popup.Accept.IsEnabled && popup.Fill.ScaleX == .5);
        popup.SelectKey(1);
        Check(popup.Accept.IsEnabled && popup.Result == 25 && switches.Count == 0);
        popup.SelectKey(0);
        Check(popup.Accept.IsEnabled && popup.Result == 24 && switches.Count == 0);
        Check(popup.Selection.Visibility == Visibility.Visible && popup.SelectedKey.Text == layout.Assignment(layout.BaseLayer,0));
        Snapshot(popup,"register-confirm");
        if (Environment.GetCommandLineArgs().Contains("--render"))
        {
            var previous = Palette.Current;
            ui.SelectTheme(Palette.Choices.Single(t => t.Id == "night"));
            Snapshot(popup,"register-night");
            ui.SelectTheme(previous);
        }
        switches.Set(0,24);
        popup.Detected(24);
        Check(popup.Accept.IsEnabled && popup.Guide.Text.Contains("0 → 1 → 0") && switches.Count == 1);
        Snapshot(popup,"cycle-confirm");
        switches.Remove(0);
        popup.Close();
        var screenKey = new TriggerDialog(device,layout,d.Columns,1,switches,true);
        switches.Set(1,24);
        screenKey.SelectKey(0);
        Check(!screenKey.Accept.IsEnabled);
        screenKey.SelectKey(1);
        Check(screenKey.Accept.IsEnabled && screenKey.Result == 25);
        Snapshot(screenKey,"display-key");
        screenKey.Close();
        switches.Remove(1);
        var independent = new LayerBindings(new() { [1]=24,[2]=25 }, [1], 26);
        Check(independent.VisibleLayer([0,2,3,4],null) == 0);
        Check(independent.VisibleLayer([0,2,3,1],null) == 1);
        Check(independent.VisibleLayer([0,2,3,0],null) == 1 && !independent.AnyHeld);
        Check(independent.VisibleLayer([],false) == 1);
        Check(independent.VisibleLayer([0,2,3,2],null) == 2);
        Check(independent.VisibleLayer([0,2,3,0],null) == 1);
        Check(independent.VisibleLayer([0,2,3,4],null) == -1);
        Check(independent.VisibleLayer([0,2,3,0],null) == -1 && independent.IsLatched(1));
        Check(independent.VisibleLayer([0,2,3,5],null) == 0);
        Check(independent.VisibleLayer([0,2,3,1],null) == 0 && independent.DisplayPinned);
        Check(independent.VisibleLayer([0,2,3,5],null) == 0 && !independent.DisplayPinned);
        Check(independent.VisibleLayer([0,2,3,0],null) == -1);
        var original = new LayerBindings(new() { [1]=24 });
        Check(original.VisibleLayer([0,2,3,1],null) == 1 && original.VisibleLayer([0,2,3,0],null) == -1);
        var legacyAlt = new LayerBindings(new() { [1]=-1 });
        Check(legacyAlt.VisibleLayer([],true) == 1 && legacyAlt.VisibleLayer([],false) == -1);
        independent.ClearState();
        Check(independent.VisibleLayer([],false) == -1);
        var displayOnly = new LayerBindings(new(),null,24);
        Check(displayOnly.HasMatrix && displayOnly.VisibleLayer([0,2,3,1],null) == 0);
        Check(displayOnly.VisibleLayer([],false) == 0);
        Check(displayOnly.VisibleLayer([0,2,3,1],null) == 0);
        Check(displayOnly.VisibleLayer([0,2,3,0],null) == 0);
        Check(displayOnly.VisibleLayer([0,2,3,1],null) == -1);
        Check(displayOnly.VisibleLayer([0,2,3,1],null) == -1);
        Check(displayOnly.VisibleLayer([0,2,3,0],null) == -1);
        var hiddenCycle = new LayerBindings(new() { [1]=24,[2]=24 },null,25);
        Check(hiddenCycle.VisibleLayer([0,2,3,1],null) == 1);
        Check(hiddenCycle.VisibleLayer([0,2,3,0],null) == -1);
        Check(hiddenCycle.VisibleLayer([0,2,3,1],null) == 2);
        Check(hiddenCycle.VisibleLayer([0,2,3,0],null) == -1);
        Check(hiddenCycle.VisibleLayer([0,2,3,2],null) == 2);
        Check(hiddenCycle.VisibleLayer([0,2,3,0],null) == 2);
        Check(hiddenCycle.VisibleLayer([0,2,3,1],null) == 1);
        Check(hiddenCycle.VisibleLayer([0,2,3,0],null) == 1);
        hiddenCycle.ClearState();
        Check(hiddenCycle.VisibleLayer([],false) == -1);
        switches.Set(1,106);
        switches.Set(2,107);
        var cycle = new LayerBindings(new() { [3]=24, [1]=24, [2]=24, [4]=25 });
        foreach (int expected in new[] { 1,2,3,1 })
        {
            Check(cycle.Active([0,2,3,1],null) == expected);
            Check(cycle.Active([0,2,3,1],null) == expected);
            Check(cycle.Active([],false) == expected);
            Check(cycle.Active([0,2,3,2],null) == 4);
            Check(cycle.Active([0,2,3,0],null) == expected);
        }
        cycle.Flip(3);
        Check(!cycle.IsLatched(1) && cycle.IsLatched(3));
        cycle.ClearToggles();
        Check(cycle.Active([0,2,3,0],null) == -1);
        var report = new byte[33];
        Check(switches.Active(report,false) == -1);
        report[13] = 4;
        Check(switches.Active(report,false) == 1);
        report[13] = 12;
        Check(switches.Active(report,false) == 2);
        report[13] = 4;
        Check(switches.Active(report,false) == 1);
        switches.Set(3,-1);
        Check(switches.Active(report,true) == 3);
        switches.Remove(1);
        Check(switches.Active(report,false) == -1);
        Check(layout.ShowLayer(0,false).Triggers[System.Windows.Forms.Keys.None] == 0);
        var mixed = new LayerBindings(new() { [1] = 106, [2] = 107 }, [1]);
        Check(mixed.Active(report,null) == 1 && mixed.Active([],false) == 1);
        Check(mixed.Active(report,null) == 1);
        report[13] = 8;
        Check(mixed.Active(report,null) == 2);
        report[13] = 0;
        Check(mixed.Active(report,null) == 1 && !mixed.AnyHeld);
        report[13] = 4;
        Check(mixed.Active(report,null) == -1 && mixed.Active(report,null) == -1);
        mixed.Flip(1);
        Check(mixed.Active(report,null) == 1);
        mixed.ClearToggles();
        Check(mixed.Active(report,null) == -1);
        mixed.ClearState();
        mixed.SetToggle(2,true);
        report[13] = 12;
        Check(mixed.Active(report,null) == 2 && mixed.IsLatched(1));
        mixed.Flip(2);
        Check(mixed.Active([],false) == 1);
        mixed.ClearState();
        Check(mixed.Active([],false) == -1);
        try
        {
            (p with { Labels = alias }).Store(testDevice);
            Check(Profile.Find(testDevice)!.Labels![custom.LabelKey(1,0)] == "電池残量");
            p.Store(testDevice);
            Check(Profile.Find(testDevice) == p);
            ui.Populate([testDevice], testDevice);
            Check(ui.Preview.Child != null && ui.Save.IsEnabled && ui.Layers.SelectedIndex == 1);
            Check(ui.BindingTitle.Text.Contains("右 Alt") && ui.RemoveKey.IsEnabled);
            ui.Layers.SelectedIndex = 0;
            Check(!ui.RemoveKey.IsEnabled);
            ui.Register(24);
            Check(ui.RemoveKey.IsEnabled && ui.BindingTitle.Text.Contains("KC_A"));
            ui.Layers.SelectedIndex = 1;
            ui.Register(24);
            Check(ui.SwitchMode.SelectedIndex == 2 && ui.Help.Text.Contains("0 → 1 → 0"));
            ui.Earlier.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(ui.Help.Text.Contains("1 → 0 → 1") && !ui.Earlier.IsEnabled);
            Snapshot(ui,"cycle");
            ui.Save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var reordered = Profile.Find(testDevice)!.Bindings();
            Check(reordered.Active([0,2,3,1],null) == 1 && reordered.CycleOrder(0) == "1 → 0 → 1");
            ui.Later.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            ui.Save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var loaded = Profile.Find(testDevice)!.Bindings();
            Check(loaded.IsCycle(0) && loaded.IsCycle(1));
            Check(loaded.Active([0,2,3,1],null) == 0 && loaded.Active([0,2,3,0],null) == 0);
            Check(loaded.Active([0,2,3,1],null) == 1);
            ui.Register(25);
            Check(ui.BindingTitle.Text.Contains("KC_B"));
            Check(ui.SwitchMode.IsEnabled && ui.SwitchMode.SelectedIndex == 0);
            ui.SwitchMode.SelectedIndex = 1;
            ui.RegisterDisplay(32);
            Check(ui.ClearDisplay.IsEnabled);
            Snapshot(ui,"toggle");
            ui.Layers.SelectedIndex = 0;
            Check(ui.SwitchMode.SelectedIndex == 0);
            ui.Layers.SelectedIndex = 1;
            Check(ui.SwitchMode.SelectedIndex == 1);
            ui.Save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var restored = Profile.Find(testDevice)!.Bindings();
            Check(restored.For(0) == 24 && restored.For(1) == 25 && restored.DisplayBit == 32);
            Check(restored.IsToggle(1) && !restored.IsToggle(0) && !restored.IsLatched(1));
            ui.Populate([testDevice],testDevice);
            Check(ui.ClearDisplay.IsEnabled);
            ui.RegisterDisplay(null);
            Check(!ui.ClearDisplay.IsEnabled);
            ui.Register(null);
            Check(!ui.RemoveKey.IsEnabled && ui.Save.IsEnabled);
            Check(!ui.SwitchMode.IsEnabled && ui.SwitchMode.SelectedIndex == 0);
            ui.Save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(Profile.Find(testDevice)!.Bindings().Count == 1);
            Snapshot(ui,"filled");
            new Profile(json,routesJson,2,24,null,new() { [2]=24,[1]=25 }).Store(testDevice);
            ui.Populate([testDevice],testDevice);
            Check(ui.SwitchMode.SelectedIndex == 3 && !ui.SwitchMode.IsEnabled && ui.Help.Text.Contains("0 → 2 → 1 → 0"));
            Snapshot(ui,"via-layers");
            ui.Layers.SelectedIndex = 1;
            Check(ui.Help.Text.Contains("L2 → 3"));
            if (Environment.GetCommandLineArgs().Contains("--render"))
            {
                var keyRows = new[] {
                    "Esc 1 2 3 4 5 6 7 8 9 0 - = Backspace",
                    "Tab Q W E R T Y U I O P [ ] \\",
                    "Caps A S D F G H J K L ; ' Enter",
                    "Shift Z X C V B N M , . / Shift",
                    "Ctrl Win Alt Space Fn Alt Menu Ctrl" };
                double[][] widths = [[1,2],[1.5,1.5],[1.75,2.25],[2.25,2.75],[1.25,1.25]];
                var labels = keyRows.SelectMany(r => r.Split(' ')).ToArray();
                var keys = keyRows.Select((row,y) => {
                    double x = 0;
                    var parts = row.Split(' ');
                    return parts.Select((k,c) => {
                        double w = y == 4 ? (c == 3 ? 6.25 : 1.25) : c == 0 ? widths[y][0] : c == parts.Length - 1 ? widths[y][1] : 1;
                        var slot = new { row = 0, col = Array.IndexOf(labels,parts[0]) + c, x, y, w };
                        x += w;
                        return slot;
                    });
                }).SelectMany(r => r).ToArray();
                var definition = System.Text.Json.JsonSerializer.Serialize(new { name="Compact 60",vendorProductId=device.Id,matrix=new {rows=1,cols=labels.Length},layouts=new {keys}});
                var fn = labels.Select((key,i) => i >= 1 && i <= 12 ? $"F{i}" : key switch {
                    "I"=>"↑", "J"=>"←", "K"=>"↓", "L"=>"→", "Backspace"=>"Del", _=>key
                }).ToArray();
                var export = System.Text.Json.JsonSerializer.Serialize(new {layers = new[]{labels,fn}});
                new Profile(definition,export,1,81).Store(testDevice);
                ui.Populate([testDevice],testDevice);
                Snapshot(ui,"standard");
                ui.DisplayTab.IsChecked = true;
                ui.PlacementView.Fill(both,screens);
                Snapshot(ui,"display-page");
                Snapshot(ui,"display-compact",670,640);
                ui.KeyboardTab.IsChecked = true;
                ui.PlacementView.Restore();
                var pressed = new System.Collections.Generic.Dictionary<int,KeyFace>();
                var example = Layout.Create(ViaDefinition.Parse(definition,d.Id),null,export,1,false);
                ui.Preview.Child = Overlay.Board(example,System.Windows.Forms.Keys.None,true,pressed);
                foreach (var theme in Palette.Choices)
                {
                    ui.SelectTheme(theme);
                    Snapshot(ui,"theme-" + theme.Id);
                }
                ui.SelectTheme(Palette.Choices[2]);
                pressed[Array.IndexOf(labels,"Fn")].Set(true);
                pressed[Array.IndexOf(labels,"I")].Set(true);
                Snapshot(ui,"pressed");
                Snapshot(ui,"compact",670,640);
                ui.SelectTheme(Palette.Choices[3]);
                pressed[Array.IndexOf(labels,"I")].Set(false);
                Snapshot(ui,"released");
            }
            ui.Layers.SelectedIndex = 0;
            Check(ui.Preview.Child != null);
            ui.DisplayTab.IsChecked = true;
            Check(ui.KeyboardPage.Visibility == Visibility.Collapsed && ui.DisplayPage.Visibility == Visibility.Visible);
            ui.PlacementView.Fill(both,screens);
            ui.KeyboardTab.IsChecked = true;
            Check(ui.KeyboardPage.Visibility == Visibility.Visible && ui.DisplayPage.Visibility == Visibility.Collapsed);
            Check(ui.PlacementView.Current == both && ui.Layers.SelectedIndex == 0);
            ui.Populate([],null);
            Check(ui.Preview.Child == null && ui.Save.IsEnabled && !ui.LearnDisplay.IsEnabled);
            ui.Save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(Placement.Load() == both && !ui.Save.IsEnabled);
            File.Delete(Path.Combine(Profile.StoreDirectory, "display.json"));
        }
        finally
        {
            File.Delete(Profile.PathFor(testDevice));
            ui.SelectTheme(systemTheme);
            File.Delete(Palette.FileName);
        }
        Console.WriteLine("Definition, mismatch, export, preview and empty setup OK");
        return 0;
    }
}
