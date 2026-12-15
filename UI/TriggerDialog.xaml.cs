using System;
using System.IO;
using System.Threading;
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
        Intro.Text = $"レイヤー {layer} の切り替えキーを登録します。\nトグルの場合は、登録後に本体を元のレイヤーに戻してください。";
        this.display = display;
        if (display)
        {
            Title = "表示キーの登録";
            Layer.Text = "全レイヤー共通";
            Intro.Text = "一度押すと表示を固定し、もう一度押すと解除します。\nキー本来の入力も届くため、普段使わないキーがおすすめです。";
        }
        ContentRendered += (_,_) => Listen();
        Closed += (_,_) => attempt?.Cancel();
        Deactivated += (_,_) => {
            if (attempt == null) return;
            attempt.Cancel();
            Failed("検出を中断しました", "この画面に戻ってから「やり直す」を押してください。");
        };
        PreviewKeyDown += (_,e) => {
            if (attempt != null && e.Key != Key.Escape && e.Key != Key.System) e.Handled = true;
        };
    }

    string NameFor(int bit) => KeyFeedback.DisplayName(layout,columns,bit,bindings);

    internal void Progress(int bit, double fraction)
    {
        Fill.ScaleX = Math.Max(0,fraction);
        Legend.Text = bit < 0 ? "?" : NameFor(bit);
        Cap.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, bit < 0 ? "Line" : "Accent");
        Legend.SetResourceReference(ForegroundProperty, bit < 0 ? "Text" : "OnAccent");
        State.Text = bit < 0 ? (display ? "表示キーを押してください" : "切り替えキーを押してください") :
            fraction < 1 ? "そのまま押し続けてください" : "キーを離してください";
        Guide.Text = bit < 0
            ? (fraction < 0 ? "少し早く離したようです。もう一度、約 1 秒押してください。" :
                display ? "表示に使うキーだけを約 1 秒押し続け、合図が出たら離します。" :
                $"手元のキーボードで、レイヤー {layer} に切り替えるキーだけを\n約 1 秒押し続け、合図が出たら離します。")
            : fraction < 1 ? "下のバーがいっぱいになるまで待ちます。" : "離すと、検出したキーを確認できます。";
    }

    async void Listen()
    {
        if (attempt != null) return;
        using var capture = new CancellationTokenSource();
        attempt = capture;
        Result = -1;
        Accept.IsEnabled = false;
        Again.Visibility = Visibility.Collapsed;
        Progress(-1,0);
        Legend.Text = "…";
        State.Text = "準備中です";
        Guide.Text = "すべてのキーから手を離してください。";
        try
        {
            await System.Threading.Tasks.Task.Delay(450,capture.Token);
            int bit = await Receiver.Learn(device, Progress, capture.Token);
            if (!capture.IsCancellationRequested) Detected(bit);
        }
        catch (Exception ex)
        {
            if (!capture.IsCancellationRequested)
                Failed("キーを検出できませんでした", ex is IOException ? ex.Message :
                    "接続を確認し、VIA を閉じてからやり直してください。");
        }
        finally { attempt = null; }
    }

    internal void Detected(int bit)
    {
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
        var draft = new LayerBindings(bindings.Snapshot(),cyclePriority: bindings.CyclePriority());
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
        Again.Visibility = Visibility.Visible;
        Accept.IsEnabled = false;
        Fill.ScaleX = 0;
    }
    void Retry(object sender, RoutedEventArgs e) => Listen();
    void Confirm(object sender, RoutedEventArgs e)
    {
        if (Result >= 0) DialogResult = true;
    }
}

