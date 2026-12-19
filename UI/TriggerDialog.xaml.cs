using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

public partial class TriggerDialog : Window
{
    readonly Device device;
    readonly Layout layout;
    readonly int columns;
    readonly int layer;
    readonly LayerBindings bindings;
    readonly bool display;
    readonly System.Collections.Generic.Dictionary<int,KeyFace> faces = new();
    RegistrationLog? log;
    CancellationTokenSource? attempt;
    internal int Result { get; private set; } = -1;

    internal TriggerDialog(Device device, Layout layout, int columns, int layer, LayerBindings bindings, bool display = false)
    {
        this.device = device;
        this.layout = layout;
        this.columns = columns;
        this.layer = layer;
        this.bindings = bindings;
        InitializeComponent();
        Layer.Text = $"レイヤー {layer}";
        this.display = display;
        if (display)
        {
            Title = "表示キーの登録";
            Layer.Text = "全レイヤー共通";
        }
        MaxWidth = SystemParameters.WorkArea.Width * .95;
        Picker.MaxHeight = Math.Clamp(SystemParameters.WorkArea.Height - 360, 110, 300);
        Picker.Child = Overlay.Board(layout.ShowLayer(layout.BaseLayer, false),
            System.Windows.Forms.Keys.None, true, faces, select: SelectKey);
        ShowPicker();
        Closed += (_,_) => CancelAttempt("dialog closed");
        Deactivated += (_,_) => {
            if (attempt == null) return;
            CancelAttempt("dialog deactivated");
            Failed("検出を中断しました", "この画面に戻ってから「やり直す」を押してください。");
        };
        PreviewKeyDown += (_,e) => {
            if (attempt != null && e.Key != Key.Escape && e.Key != Key.System) e.Handled = true;
        };
    }

    void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    void CloseDialog(object sender, RoutedEventArgs e) => Close();

    string NameFor(int bit) => KeyFeedback.DisplayName(layout,columns,bit,bindings);

    internal void Progress(int bit, double fraction)
    {
        Fill.ScaleX = Math.Max(0,fraction);
        Legend.Text = bit < 0 ? "?" : NameFor(bit);
        Cap.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, bit < 0 ? "Line" : "Accent");
        Legend.SetResourceReference(ForegroundProperty, bit < 0 ? "Text" : "OnAccent");
        if (bit == KeyCapture.ReleaseAll)
        {
            State.Text = "すべてのキーを離してください";
            Guide.Text = "手を離すと自動で入力待ちに戻ります。";
            return;
        }
        State.Text = bit < 0 ? (display ? "表示キーを押してください" : "切り替えキーを押してください") :
            fraction < 1 ? "そのまま押し続けてください" : "キーを離してください";
        Guide.Text = bit < 0
            ? (fraction < 0 ? "少し早く離したようです。もう一度、約 1 秒押してください。" :
                display ? "表示に使うキーだけを約 1 秒押し続け、合図が出たら離します。" :
                $"手元のキーボードで、レイヤー {layer} に切り替えるキーだけを\n約 1 秒押し続け、合図が出たら離します。")
            : fraction < 1 ? "下のバーがいっぱいになるまで待ちます。" : "離すと、検出したキーを確認できます。";
    }

    void CancelAttempt(string reason)
    {
        var current = attempt;
        attempt = null;
        if (current == null) return;
        current.Cancel();
        log?.Write(reason);
    }

    async void Listen()
    {
        if (attempt != null) return;
        using var capture = new CancellationTokenSource();
        attempt = capture;
        var log = this.log = new RegistrationLog(device.Id, display, layer);
        log.Write($"protocol={bindings.Protocol?.ToString() ?? "unknown"} columns={columns}");
        Result = -1;
        Accept.IsEnabled = false;
        Again.Visibility = Visibility.Collapsed;
        Logs.Visibility = Visibility.Collapsed;
        Accept.Visibility = Visibility.Visible;
        Progress(-1,0);
        Legend.Text = "…";
        State.Text = "準備中です";
        Guide.Text = "すべてのキーから手を離してください。";
        try
        {
            var token = capture.Token;
            await Task.Delay(150,token);
            bool listening = false;
            bool detectedInput = false;
            var updates = new Progress<(int bit, double fraction)>(sample =>
            {
                if (attempt != capture || token.IsCancellationRequested) return;
                Progress(sample.bit, sample.fraction);
                if (!listening && sample.bit == -1)
                {
                    listening = true;
                    log.Write("input prompt displayed");
                }
                if (!detectedInput && sample.bit >= 0)
                {
                    detectedInput = true;
                    log.Write("single key detected");
                }
            });
            var mask = KeyFeedback.CaptureMask(layout, columns, bindings);
            int bit = await Receiver.Learn(device, mask, updates, token, log);
            token.ThrowIfCancellationRequested();
            Detected(bit);
            log.Write(Result < 0 ? "binding conflict" : "detection complete");
        }
        catch (OperationCanceledException ex)
        {
            if (!capture.IsCancellationRequested) log.Write("response timeout", ex);
            if (attempt == capture)
                Failed("キーボードからの応答がありません", "VIA を閉じ、USB 接続を確認してから「やり直す」を押してください。");
        }
        catch (Exception ex)
        {
            log.Write("detection failed", ex);
            if (attempt == capture)
                Failed("キーを検出できませんでした", ex is IOException ? ex.Message :
                    "接続を確認し、VIA を閉じてからやり直してください。");
        }
        finally { if (attempt == capture) attempt = null; }
    }

    internal void Detected(int bit)
    {
        Logs.Visibility = Visibility.Collapsed;
        Accept.Visibility = Visibility.Visible;
        Progress(bit,1);
        if (display && bindings.UsesLayerKey(bit) || !display && bindings.DisplayBit == bit)
        {
            Failed(display ? "切り替えキーに登録済みです" : "表示キーに登録済みです",
                "表示キーと切り替えキーには別々のキーを選んでください。");
            return;
        }
        if (display)
        {
            Result = bit;
            State.Text = "このキーを表示キーに登録しますか？";
            Guide.Text = "すべてのレイヤーで共通の表示キーとして使います。";
            Again.Visibility = Visibility.Visible;
            Accept.IsEnabled = true;
            return;
        }
        var draft = new LayerBindings(bindings.Snapshot(),cyclePriority: bindings.CyclePriority()) { Protocol = bindings.Protocol };
        draft.Set(layer, bit);
        draft.ReadModes(layout,columns);
        Result = bit;
        bool cycle = draft.IsCycle(layer);
        State.Text = cycle ? "このキーでレイヤーを巡回しますか？" : "このキーを登録しますか？";
        Guide.Text = draft.FromVia(layer) ? "各レイヤーの MO・TG・TO に従います。登録後に切り替え先を確認できます。"
            : cycle ? $"押すたびに {draft.CycleOrder(layer)} の順に進みます。\nキーボード本体の設定は変わりません。"
            : "登録後、設定画面の「保存して使う」で確定します。";
        Again.Visibility = Visibility.Visible;
        Accept.IsEnabled = true;
    }

    void Failed(string title, string description)
    {
        Result = -1;
        State.Text = title;
        Guide.Text = description;
        Logs.Visibility = Visibility.Visible;
        Accept.Visibility = Visibility.Collapsed;
        Again.Visibility = Visibility.Visible;
        Accept.IsEnabled = false;
        Fill.ScaleX = 0;
    }
    void OpenLogs(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!File.Exists(RegistrationLog.FileName)) throw new IOException();
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(RegistrationLog.DirectoryPath)
                { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            Guide.Text = @"ログを開けませんでした。%LOCALAPPDATA%\KeyChangeOverlay\Logs を確認してください。";
        }
    }
    void ShowPicker()
    {
        CancelAttempt("switched to layout");
        log = null;
        Picker.Visibility = Visibility.Visible;
        Cap.Visibility = Meter.Visibility = Again.Visibility = Logs.Visibility = Visibility.Collapsed;
        Method.Content = "実機で長押しして選ぶ";
        Intro.Text = display ? "表示を固定・解除するキーをレイヤー 0 の配列から選んでください。"
            : $"レイヤー {layer} に切り替えるキーをレイヤー 0 の配列から選んでください。";
        Result = -1;
        Accept.Visibility = Visibility.Visible;
        Accept.IsEnabled = false;
        int? existing = display ? bindings.DisplayBit : bindings.For(layer);
        int index = existing is >= 24 ? KeyFeedback.KeyIndex(layout, columns, existing.Value, bindings) : -1;
        Highlight(index);
        State.Text = index < 0 ? "キーをクリックしてください" : "登録中のキー";
        Guide.Text = "キーボード本体の割り当ては変わりません。";
    }

    void Highlight(int selected)
    {
        Selection.Visibility = selected < 0 ? Visibility.Collapsed : Visibility.Visible;
        SelectedKey.Text = selected < 0 ? "" : layout.Assignment(layout.BaseLayer, selected);
        foreach (var (index, face) in faces) face.Set(index == selected);
    }

    internal void SelectKey(int index)
    {
        if (Picker.Visibility != Visibility.Visible) return;
        Highlight(index);
        if (KeyFeedback.LayoutBit(layout, columns, bindings, index) is not int bit)
        {
            Result = -1;
            Accept.IsEnabled = false;
            State.Text = "このキーの押下位置を取得できません";
            Guide.Text = "別のキーを選んでください。";
            return;
        }
        Detected(bit);
        Again.Visibility = Logs.Visibility = Visibility.Collapsed;
        Accept.Visibility = Visibility.Visible;
        if (Result < 0) return;
        State.Text = "選択中のキー";
        if (bindings.Protocol == null)
            Guide.Text = "通信形式を推定しています。位置がずれる場合は実機で長押しして選んでください。";
    }

    void ChangeMethod(object sender, RoutedEventArgs e)
    {
        if (Picker.Visibility != Visibility.Visible) { ShowPicker(); return; }
        Picker.Visibility = Visibility.Collapsed;
        Selection.Visibility = Visibility.Collapsed;
        Cap.Visibility = Meter.Visibility = Visibility.Visible;
        Method.Content = "レイアウトから選ぶ";
        Intro.Text = display ? "表示に使うキーだけを長押ししてください。"
            : $"レイヤー {layer} の切り替えキーを長押ししてください。トグルの場合は登録後に元のレイヤーに戻してください。";
        Listen();
    }
    void Retry(object sender, RoutedEventArgs e) => Listen();
    void Confirm(object sender, RoutedEventArgs e)
    {
        if (Result >= 0)
        {
            log?.Write("registration confirmed");
            DialogResult = true;
        }
    }
}

