using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

public partial class Setup : Window
{
    internal Action<Placement>? PlacementSaved;
    internal readonly PlacementPanel PlacementView;
    Placement original = Placement.Load();
    internal Layout? CurrentLayout => layout;
    void TryDisplay(object sender, RoutedEventArgs e) => PlacementView.ShowTrial();
    void RestorePlacement(object sender, RoutedEventArgs e) => PlacementView.Restore();

    void SwitchPage(object sender, RoutedEventArgs e)
    {
        bool display = DisplayTab.IsChecked == true;
        KeyboardPage.Visibility = display ? Visibility.Collapsed : Visibility.Visible;
        DisplayPage.Visibility = display ? Visibility.Visible : Visibility.Collapsed;
        Title = display ? "KeyChangeOverlay  •  表示設定" : "KeyChangeOverlay  •  キーボード設定";
        if (Notice.Text == KeyboardHint || Notice.Text == DisplayHint)
            Notice.Text = display ? DisplayHint : KeyboardHint;
        WatchPreview();
    }

    const string KeyboardHint = "プレビューのキーを右クリックすると、表示名を編集できます。";
    const string DisplayHint = "表示キーは機器ごとに、位置・サイズ・不透明度は全機種共通で保存します。";
    bool CanSaveProfile => layout != null && (bindings.DisplayBit.HasValue || bindings.Count > 0 || previouslyRegistered);

    void UpdateSave() => Save.IsEnabled = !busy && (CanSaveProfile || PlacementView.Current != original);

    internal Action? Search;
    internal Action<Device, Profile, Layout>? Completed;
    internal Device? Selected => Devices.SelectedItem as Device;
    CancellationTokenSource operation = new();
    string? definition, saved;
    ushort[][]? raw;
    ViaDefinition? model;
    Layout? layout;
    Dictionary<string,string> labels = new();
    readonly Dictionary<int,KeyFace> caps = new();
    CancellationTokenSource previewStop = new();
    LayerBindings bindings = new();
    bool previouslyRegistered;
    bool busy;

    public Setup()
    {
        InitializeComponent();
        PlacementHost.Content = PlacementView = new PlacementPanel(original, () => layout);
        PlacementView.Edited = UpdateSave;
        DisplayTab.Checked += SwitchPage;
        KeyboardTab.Checked += SwitchPage;
        SyncThemes();
        ThemeList.SelectionChanged += (_,_) => {
            if (ThemeList.SelectedItem is Palette theme && theme != Palette.Current) SelectTheme(theme);
        };
        Root.SizeChanged += (_, e) => Preview.MaxHeight = Math.Clamp(e.NewSize.Height - 600, 160, 420);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 12);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 12);
        IsVisibleChanged += (_, _) => {
            if (IsVisible)
            {
                original = Placement.Load();
                PlacementView.Fill(original, DisplayTarget.Connected());
            }
            else KeyboardTab.IsChecked = true;
            WatchPreview();
        };
        Clear();
        Closing += (_, e) => { e.Cancel = true; operation.Cancel(); Hide(); };
    }

    internal void SelectTheme(Palette theme)
    {
        try { if (theme != Palette.Current) theme.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("テーマカラーを保存できませんでした。\n" + ex.Message, "KeyChangeOverlay");
        }
        SyncThemes();
    }

    void SyncThemes()
    {
        ThemeList.ItemsSource = Palette.Custom is Palette custom ? Palette.Choices.Append(custom) : Palette.Choices;
        ThemeList.SelectedItem = Palette.Current;
    }

    void EditColors(object sender, RoutedEventArgs e)
    {
        var editor = new ThemeEditor { Owner = this };
        if (editor.ShowDialog() == true) SelectTheme(editor.Result!);
    }

    void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void CloseSetup(object sender, RoutedEventArgs e) => Close();

    CancellationToken Start()
    {
        operation.Cancel();
        operation.Dispose();
        operation = new();
        return operation.Token;
    }

    void Clear()
    {
        previewStop.Cancel();
        caps.Clear();
        labels = new();
        model = null;
        candidate = null;
        Import.Content = "保存 JSON を使う";
        definition = saved = null;
        raw = null;
        bindings = new();
        previouslyRegistered = false;
        layout = null;
        Layers.Items.Clear();
        Preview.Child = null;
        Empty.Visibility = Visibility.Visible;
        Model.Text = "配列プレビュー";
        Source.Text = "配列の確認後に本体から割り当てを取得します。";
        Notice.Text = "";
        busy = false;
        UpdateControls();
    }

    void UpdateControls()
    {
        int layer = Layers.SelectedIndex;
        int? bit = bindings.For(layer);
        bool connected = Selected != null;
        Status.Text = connected ? "接続中" : "接続待ち";
        Indicator.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, connected ? "Accent" : "Muted");
        EmptyTitle.Text = !connected ? "キーボードを接続してください" : busy ? "配列を読み込んでいます…" :
            model == null ? "機種定義 JSON をドロップ" : "割り当てを読み込めませんでした";
        EmptyHint.Text = !connected ? "VIA 対応の USB キーボードまたはレシーバーを探しています。" :
            busy ? "キーボードの接続を維持してください。" : model == null ?
            "メーカーが配布する VIA の Design 用ファイルを使います。" : "保存 JSON からも割り当てを読み込めます。";
        BindingTitle.Text = layer < 0 || layout == null ? "切り替えキー" : $"切り替えキー　·　{LayerTitle(layer)}";
        Learn.Content = bit.HasValue ? "再登録" : "キーを登録";
        RemoveKey.IsEnabled = !busy && layout != null && bit.HasValue;
        SwitchMode.IsEnabled = RemoveKey.IsEnabled && !bindings.FromVia(layer) && !bindings.IsCycle(layer);
        SwitchMode.SelectedIndex = bindings.FromVia(layer) ? 3 : bindings.IsCycle(layer) ? 2 : bindings.ManualToggle(layer) ? 1 : 0;
        OrderButtons.Visibility = bindings.IsCycle(layer) ? Visibility.Visible : Visibility.Collapsed;
        Earlier.IsEnabled = !busy && bindings.CanMove(layer,-1);
        Later.IsEnabled = !busy && bindings.CanMove(layer,1);
        bool registered = bindings.DisplayBit.HasValue;
        DisplayTitle.Text = "表示キー    ·    " + (layout != null && bindings.DisplayBit is int display
            ? KeyFeedback.DisplayName(layout, model!.Columns, display, bindings) : "未登録");
        LearnDisplay.IsEnabled = !busy && layout != null;
        LearnDisplay.Content = registered ? "表示キーを変更" : "表示キーを登録";
        ClearDisplay.IsEnabled = LearnDisplay.IsEnabled && registered;
        UpdateSave();
        Browse.IsEnabled = Selected != null;
        Import.IsEnabled = !busy && model != null;
        Learn.IsEnabled = !busy && layout != null;
        LayerBar.Visibility = layout == null ? Visibility.Collapsed : Visibility.Visible;
        Layers.IsEnabled = !busy && layout != null;
        Help.Text = layout == null ? "配列を読み込むと、表示するレイヤーとキーを選べます。"
            : !bit.HasValue ? "切り替えキーを登録すると、各レイヤーの MO・TG・TO を自動判定します。"
            : bindings.FromVia(layer) ? bindings.Describe(layer)
            : bindings.IsCycle(layer) ? $"巡回順　{bindings.CycleOrder(layer)}　（レイヤー {layer} を移動）"
            : "本体のレイヤー切り替えに合わせて選んでください。キーボードの設定は変更されません。";
    }

    internal void Populate(Device[] devices, Device? preferred)
    {
        Start();
        Devices.ItemsSource = null;
        Devices.ItemsSource = devices;
        Devices.SelectedItem = devices.FirstOrDefault(d => d == preferred) ?? devices.FirstOrDefault();
        if (Selected == null)
        {
            Clear();
            Connection.Text = "接続しても表示されない場合は、VIA を閉じて再検索してください。";
            Notice.Text = "接続すると自動で再検索します。";
        }
    }

    void Rescan(object sender, RoutedEventArgs e) => Search?.Invoke();

    async void SelectDevice(object sender, SelectionChangedEventArgs e)
    {
        var token = Start();
        Clear();
        if (Selected is not Device device) return;
        Connection.Text = "登録済みの設定を確認しています…";
        try
        {
            var p = Profile.Find(device);
            if (p != null)
            {
                Connection.Text = "登録済みの設定です。別の JSON で変更できます。";
                bindings = p.Bindings();
                previouslyRegistered = true;
                labels = p.Labels == null ? new() : new(p.Labels);
                await Read(device, p.Definition, p.Saved, p.Layer, token);
                return;
            }
            Connection.Text = "VIA の公開カタログで機種を検索中…";
            int version;
            using (var file = Receiver.Open(device)) version = await Receiver.Version(file, token);
            if (token.IsCancellationRequested) return;
            if (version is < 7 or > 255) throw new IOException();
            string json = await Profile.Lookup(device, version, token);
            if (token.IsCancellationRequested) return;
            Connection.Text = "同じ ID の候補です。機種が違う場合はメーカーの JSON を選んでください。";
            var d = ViaDefinition.Parse(json, device.Id);
            if (!Matches(device.Product, d.Name))
            {
                Model.Text = $"候補「{d.Name}」と接続名が異なります。";
                Source.Text = "正しい機種定義を選択してください。";
                candidate = json;
                Import.Content = "この候補を試す";
                Import.IsEnabled = true;
                return;
            }
            await Read(device, json, null, 1, token);
        }
        catch (Exception)
        {
            if (token.IsCancellationRequested) return;
            Connection.Text = "自動で特定できませんでした。機種定義 JSON を選んでください。";
        }
    }

    string? candidate;
    static bool Matches(string a, string b)
    {
        static string Clean(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        return Clean(a).Length > 0 && Clean(a) == Clean(b);
    }

    async Task Read(Device device, string json, string? export, int layer, CancellationToken token)
    {
        var d = ViaDefinition.Parse(json, device.Id);
        candidate = null;
        definition = json;
        model = d;
        saved = export;
        raw = null;
        layout = null;
        Layers.Items.Clear();
        Preview.Child = null;
        Empty.Visibility = Visibility.Visible;
        Model.Text = $"{d.Name}   ·   {d.Rows.Sum(r => r.Length)} キー";
        Source.Text = "本体のレイヤーを読み込み中…";
        Import.Content = "保存 JSON を使う";
        busy = true;
        Notice.Text = "";
        previewStop.Cancel();
        UpdateControls();
        try
        {
            int count;
            if (export == null)
            {
                using var file = Receiver.Open(device);
                var map = await Receiver.Keymap(file, d.Size, token);
                if (token.IsCancellationRequested) return;
                raw = map;
                count = map.Length;
            }
            else
            {
                using var doc = JsonDocument.Parse(export);
                count = doc.RootElement.GetProperty("layers").GetArrayLength();
                if (count is < 1 or > 256) throw new InvalidDataException("レイヤー数が不正です。");
            }
            layer = Math.Min(layer, count - 1);
            layout = Layout.Create(d, raw, export, layer, bindings.For(layer) == LayerBindings.RightAlt, labels);
            bindings.Limit(count);
            bindings.ReadModes(layout, d.Columns);
            for (int i = 0; i < count; i++) Layers.Items.Add(new ListBoxItem { Content = i, ToolTip = LayerTitle(i) });
            Layers.SelectedIndex = layer;
            Source.Text = $"{(export == null ? "本体から取得" : "保存 JSON")}   ·   {count} レイヤー";
            Import.Content = export == null ? "保存 JSON を使う" : "本体から取得";
            Notice.Text = DisplayTab.IsChecked == true ? DisplayHint : KeyboardHint;
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            Source.Text = "VIA の Save + Load で保存した JSON も使用できます。";
            Notice.Text = ex is InvalidDataException ? ex.Message : "取得できませんでした。VIA を閉じて再検索してください。";
        }
        finally
        {
            if (!token.IsCancellationRequested) { busy = false; UpdateControls(); WatchPreview(); }
        }
    }

    void SelectLayer(object sender, SelectionChangedEventArgs e) => Render();
    string LayerTitle(int layer)
    {
        string key = bindings.For(layer) switch {
            null => "未登録",
            LayerBindings.RightAlt => "右 Alt",
            int bit => KeyFeedback.DisplayName(layout!, model!.Columns, bit, bindings)
        };
        return $"レイヤー {layer}（{key}）";
    }

    void MoveEarlier(object sender, RoutedEventArgs e) => MoveLayer(-1);
    void MoveLater(object sender, RoutedEventArgs e) => MoveLayer(1);
    void MoveLayer(int delta)
    {
        bindings.Move(Layers.SelectedIndex,delta);
        Notice.Text = "巡回順を変更しました。「保存して使う」で確定します。";
        UpdateControls();
    }

    void ChangeMode(object sender, SelectionChangedEventArgs e)
    {
        int layer = Layers.SelectedIndex;
        bool toggle = SwitchMode.SelectedIndex == 1;
        if (bindings.For(layer) == null || bindings.FromVia(layer) || bindings.IsCycle(layer) || SwitchMode.SelectedIndex < 0 || bindings.ManualToggle(layer) == toggle) return;
        bindings.SetToggle(layer, toggle);
        Notice.Text = $"レイヤー {layer} の切り替え方式を変更しました。「保存して使う」で確定します。";
        UpdateControls();
    }

    void Unregister(object sender, RoutedEventArgs e) => Register(null);
    void UnregisterDisplay(object sender, RoutedEventArgs e) => RegisterDisplay(null);
    internal void RegisterDisplay(int? bit)
    {
        bindings.SetDisplay(bit);
        Notice.Text = bit == null ? "表示キーを解除しました。「保存して使う」で確定します。"
            : "表示キーを登録しました。「保存して使う」で確定します。";
        UpdateControls();
    }

    internal void Register(int? bit)
    {
        int layer = Layers.SelectedIndex;
        if (layout == null || layer < 0) return;
        if (bit == null) bindings.Remove(layer);
        else bindings.Set(layer, bit.Value);
        bindings.ReadModes(layout, model!.Columns);
        ((ListBoxItem)Layers.Items[layer]).ToolTip = LayerTitle(layer);
        Notice.Text = $"レイヤー {layer} のキーを{(bit == null ? "解除" : "登録")}しました。「保存して使う」で確定します。";
        Render();
    }
    void Render()
    {
        if (model != null && Layers.SelectedIndex >= 0)
        {
            layout = Layout.Create(model, raw, saved, Layers.SelectedIndex,
                bindings.For(Layers.SelectedIndex) == LayerBindings.RightAlt, labels);
            caps.Clear();
            Preview.Child = Overlay.Board(layout, layout.Triggers.Keys.First(), true, caps, EditLabel);
            Empty.Visibility = Visibility.Collapsed;
        }
        UpdateControls();
        WatchPreview();
    }

    void EditLabel(int index)
    {
        if (busy || layout == null) return;
        var before = layout;
        int layer = Layers.SelectedIndex;
        var editor = new LabelEditor(before, layer, index) { Owner = this };
        if (editor.ShowDialog() != true || !ReferenceEquals(layout, before)) return;
        string key = before.LabelKey(layer, index);
        if (editor.Result == null) labels.Remove(key);
        else labels[key] = editor.Result;
        Render();
        Notice.Text = "表示名を変更しました。「保存して使う」で確定します。";
    }

    async void WatchPreview()
    {
        previewStop.Cancel();
        previewStop.Dispose();
        previewStop = new();
        var token = previewStop.Token;
        if (!IsVisible || DisplayTab.IsChecked == true || busy || layout == null || model == null || Selected is not Device device) return;
        var feedback = new KeyFeedback(model.Columns, bindings);
        try
        {
            using var file = Receiver.Open(device);
            while (!token.IsCancellationRequested)
            {
                if (IsActive && WindowState != WindowState.Minimized)
                {
                    var report = await Receiver.Matrix(file, token);
                    token.ThrowIfCancellationRequested();
                    feedback.Sample(layout, report, Environment.TickCount64);
                }
                else feedback.Clear();
                foreach (var (index, face) in caps)
                    face.Set(feedback.Down(index, Environment.TickCount64));
                await Task.Delay(IsActive ? 22 : 200, token);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            if (!token.IsCancellationRequested)
            {
                foreach (var face in caps.Values) face.Set(false);
                Notice.Text = "実機の押下状態を取得できません。プレビューをクリックして試せます。";
            }
        }
    }

    static string? Pick()
    {
        var picker = new OpenFileDialog { Filter = "VIA JSON|*.json" };
        return picker.ShowDialog() == true ? picker.FileName : null;
    }
    void Choose(object sender, RoutedEventArgs e) => OpenJson(Pick(), false);
    void Dropped(object sender, DragEventArgs e)
    {
        if (DisplayTab.IsChecked == true) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) OpenJson(files.FirstOrDefault(), false);
    }
    async void LoadSaved(object sender, RoutedEventArgs e)
    {
        if (Selected is not Device device) return;
        if (candidate != null || saved != null)
            await Read(device, candidate ?? definition!, null, 1, Start());
        else OpenJson(Pick(), true);
    }

    async void OpenJson(string? path, bool export)
    {
        if (path == null || Selected is not Device device) return;
        try
        {
            if (new FileInfo(path).Length > 2_000_000) throw new InvalidDataException("JSON が大きすぎます。");
            string json = File.ReadAllText(path);
            if (export)
            {
                using var doc = JsonDocument.Parse(json);
                Layout.Create(model!, null, json, 0, false);
                json = JsonSerializer.Serialize(new { layers = doc.RootElement.GetProperty("layers") });
            }
            else ViaDefinition.Parse(json, device.Id);
            Connection.Text = "選択した JSON を使用します。保存後は次回から自動で認識します。";
            await Read(device, export ? definition! : json, export ? json : null, 1, Start());
        }
        catch (Exception ex)
        {
            Notice.Text = ex is InvalidDataException ? ex.Message : "ファイルを読み込めません。JSON の種類と形式を確認してください。";
        }
    }

    void Calibrate(object sender, RoutedEventArgs e)
    {
        if (busy || Selected is not Device device || layout == null || model == null) return;
        int layer = Layers.SelectedIndex;
        var token = Start();
        busy = true;
        previewStop.Cancel();
        foreach (var face in caps.Values) face.Set(false);
        UpdateControls();
        try
        {
            bool display = sender == LearnDisplay;
            var popup = new TriggerDialog(device, layout, model.Columns, layer, bindings, display) { Owner = this };
            using var close = token.Register(() => popup.Dispatcher.InvokeAsync(() => {
                if (popup.IsVisible) popup.Close();
            }));
            if (popup.ShowDialog() == true && !token.IsCancellationRequested)
            {
                if (display) RegisterDisplay(popup.Result);
                else Register(popup.Result);
            }
        }
        finally { if (!token.IsCancellationRequested) { busy = false; UpdateControls(); WatchPreview(); } }
    }

    void Finish(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        var options = PlacementView.Current;
        if (options != original)
        {
            try { options.Save(); }
            catch (Exception ex) { Notice.Text = ex.Message; return; }
            original = options;
            PlacementSaved?.Invoke(options);
            UpdateSave();
            if (!CanSaveProfile)
            {
                Notice.Text = "表示位置とサイズを保存しました。";
                return;
            }
        }
        if (Selected is not Device device || layout == null || definition == null) return;
        int layer = Layers.SelectedIndex;
        var p = new Profile(definition, saved, layer, bindings.For(layer) ?? -1,
            labels.Count == 0 ? null : new(labels), bindings.Snapshot(), bindings.ToggleSnapshot(), bindings.DisplayBit, bindings.CyclePriority());
        try { p.Store(device); }
        catch (Exception ex) { Notice.Text = ex.Message; return; }
        Completed?.Invoke(device, p, layout);
    }

    internal void Dismiss()
    {
        operation.Cancel();
        Hide();
    }
}
