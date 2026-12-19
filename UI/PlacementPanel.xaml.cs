using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Keys = System.Windows.Forms.Keys;

public partial class PlacementPanel : UserControl
{
    internal Action? Edited;
    readonly Func<Layout?> source;
    readonly OverlayGroup trial = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(4) };
    readonly DispatcherTimer screens = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly Layout sample;
    Size natural;
    Layout? miniature;
    DisplayTarget[] connected = [];
    double x, y;
    Vector grab;
    Rect travel;
    Window? owner;
    bool ready;
    static readonly string[] Labels = ["左上","上中央","右上","左中央","中央","右中央","左下","下中央","右下"];
    record Choice(string Id,string Label)
    {
        public override string ToString() => Label;
    }

    internal static Layout Example()
    {
        string[] labels = "Esc 1 2 3 4 5 6 7 8 9 0 Del Tab Q W E R T Y U I O P [ ] Caps A S D F G H J K L ; Enter Shift Z X C V B N M , . / Fn".Split(' ');
        var fn = labels.ToArray();
        for (int i=1;i<=10;i++) fn[i] = $"F{i}";
        var rows = Enumerable.Range(0,4).Select(r => Enumerable.Range(0,12)
            .Select(c => new Slot(12*r+c,1,c,r,1)).ToArray()).ToArray();
        return new Layout(rows,new() { [Keys.None] = 1 },.89,[labels,fn],0,false);
    }

    internal PlacementPanel(Placement settings, Func<Layout?> source)
    {
        this.source = source;
        InitializeComponent();
        sample = Example();
        for (int i=0;i<9;i++)
        {
            int index = i;
            var b = new Button { Content = new[]{"↖","↑","↗","←","●","→","↙","↓","↘"}[i],
                FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = i == 4 ? 14 : 20,
                Margin = new Thickness(3), Height=double.NaN, Padding=new Thickness(0), ToolTip=Labels[i] };
            System.Windows.Automation.AutomationProperties.SetName(b,Labels[i]);
            b.Click += (_,_) => { x = index%3/2d; y = index/3/2d; UpdateView(); };
            Positions.Children.Add(b);
        }
        Fill(settings, DisplayTarget.Connected());
        SizeChanged += ResizeStage;
        Loaded += (_,_) => {
            owner = Window.GetWindow(this);
            if (owner != null) owner.SizeChanged += ResizeStage;
            ArrangeMiniature(Current);
        };
        Unloaded += (_,_) => {
            if (owner != null) owner.SizeChanged -= ResizeStage;
            owner = null;
        };
        timer.Tick += (_,_) => { timer.Stop(); trial.Hide(); };
        screens.Tick += (_,_) => {
            var now = DisplayTarget.Connected();
            if (!now.SequenceEqual(connected)) { Fill(Current, now); trial.Reposition(); }
            if (!ReferenceEquals(miniature,source() ?? sample)) UpdateView();
        };
        IsVisibleChanged += (_,_) => {
            if (IsVisible) { UpdateView(); screens.Start(); }
            else { timer.Stop(); screens.Stop(); trial.Dispose(); }
        };
    }

    internal Placement Current => new((Targets.SelectedItem as Choice)?.Id ?? "primary",x,y,(int)Scale.Value,(int)Alpha.Value);

    internal void Fill(Placement options, DisplayTarget[] devices)
    {
        ready = false;
        connected = devices;
        Targets.Items.Clear();
        Targets.Items.Add(new Choice("primary","メインディスプレイ"));
        Targets.Items.Add(new Choice("all",$"すべてのディスプレイ    ·    {connected.Length} 台"));
        foreach (var s in connected) Targets.Items.Add(new Choice(s.Id,s.Name));
        var choice = Targets.Items.Cast<Choice>().FirstOrDefault(c => c.Id == options.Target);
        if (choice == null)
        {
            choice = new Choice(options.Target,"選択したディスプレイ（未接続）");
            Targets.Items.Add(choice);
        }
        Targets.SelectedItem = choice;
        x = options.X; y = options.Y; Scale.Value = options.Width; Alpha.Value = options.Opacity;
        ready = true;
        UpdateView();
    }

    void Changed(object sender, RoutedEventArgs e) => UpdateView();
    void ResizeStage(object sender, SizeChangedEventArgs e) => ArrangeMiniature(Current);

    void UpdateView()
    {
        if (!ready) return;
        var data = source() ?? sample;
        if (!ReferenceEquals(miniature,data))
        {
            miniature = data;
            var board = Overlay.Board(data, data.Triggers.Keys.First());
            TextOptions.SetTextFormattingMode(board, TextFormattingMode.Ideal);
            KeysPreview.Child = board;
            board.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            natural = board.DesiredSize;
        }
        var p = Current;
        Info.Text = p.Target == "all" ? "各画面の同じ位置に表示します。縮小図はメインディスプレイです。"
            : p.Target != "primary" && !connected.Any(d => d.Id == p.Target)
            ? "再接続されるまではメインディスプレイに表示します。"
            : "タスクバーを除いた領域に表示します。";
        ScaleText.Text = $"{p.Width}%";
        AlphaText.Text = $"{p.Opacity}%";
        PositionLabel.Text = $"横 {x:P0}    縦 {y:P0}";
        for (int i=0; i<9; i++)
        {
            var b = (Button)Positions.Children[i];
            bool selected = x == i%3/2d && y == i/3/2d;
            if (selected) { b.SetResourceReference(BackgroundProperty,"Accent"); b.SetResourceReference(ForegroundProperty,"OnAccent"); PositionLabel.Text = Labels[i]; }
            else { b.ClearValue(BackgroundProperty); b.ClearValue(ForegroundProperty); }
        }
        ArrangeMiniature(p);
        Edited?.Invoke();
        if (timer.IsEnabled && !Stage.IsMouseCaptured) ShowTrial();
    }

    void ArrangeMiniature(Placement p)
    {
        if (!ready || connected.Length == 0 || ActualWidth <= 0) return;
        var targets = p.Resolve(connected);
        var screen = targets.FirstOrDefault(s => s.Primary) ?? targets[0];
        var area = screen.Area;
        if (area.Width <= 0 || area.Height <= 0) return;
        double inset = 2 * (ScreenFrame.Padding.Left + ScreenFrame.BorderThickness.Left);
        double available = Math.Max(1, ActualWidth - ControlsColumn.Width.Value - inset);
        // Reserve space for the controls above and below the screen in each host.
        double controlsHeight = owner is Setup ? 592 : 430;
        double height = Math.Clamp((owner?.ActualHeight ?? 648) - controlsHeight, 218, 680);
        double factor = Math.Min(available / area.Width, height / area.Height);
        double w = Stage.Width = area.Width * factor;
        double h = Stage.Height = area.Height * factor;
        Across.X2 = w; Across.Y1 = Across.Y2 = h/2;
        Down.Y2 = h; Down.X1 = Down.X2 = w/2;

        var frame = p.Frame(area, natural, screen.DpiScale);
        Mini.Width = frame.Width * factor;
        Mini.Height = frame.Height * factor;
        KeysPreview.Opacity = p.Opacity/100d;
        Canvas.SetLeft(Mini,(frame.Left-area.Left)*factor);
        Canvas.SetTop(Mini,(frame.Top-area.Top)*factor);
        var start = (p with { X = 0, Y = 0 }).Frame(area, natural, screen.DpiScale);
        var end = (p with { X = 1, Y = 1 }).Frame(area, natural, screen.DpiScale);
        travel = new Rect((start.Left-area.Left)*factor, (start.Top-area.Top)*factor,
            (end.Left-start.Left)*factor, (end.Top-start.Top)*factor);
    }

    void Press(object sender, MouseButtonEventArgs e)
    {
        Point point = e.GetPosition(Stage);
        var rect = new Rect(Canvas.GetLeft(Mini),Canvas.GetTop(Mini),Mini.Width,Mini.Height);
        grab = rect.Contains(point) ? point - rect.TopLeft : new Vector(rect.Width/2,rect.Height/2);
        Stage.CaptureMouse();
        Drag(sender,e);
    }
    void Drag(object sender, MouseEventArgs e)
    {
        if (!Stage.IsMouseCaptured) return;
        var point = e.GetPosition(Stage) - grab;
        if (travel.Width > 0) x = Math.Clamp((point.X-travel.X)/travel.Width,0,1);
        if (travel.Height > 0) y = Math.Clamp((point.Y-travel.Y)/travel.Height,0,1);
        UpdateView();
    }
    void Release(object sender, MouseButtonEventArgs e) { Stage.ReleaseMouseCapture(); UpdateView(); }
    internal void ShowTrial()
    {
        timer.Stop();
        trial.Settings = Current;
        trial.Display(source() ?? sample);
        timer.Start();
    }
    internal void Restore() => Fill(new(),connected);
}

