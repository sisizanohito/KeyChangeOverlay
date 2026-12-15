using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;

public partial class ThemeEditor : Window
{
    internal Palette? Result { get; private set; }
    readonly List<TextBox> fields = new();

    public ThemeEditor()
    {
        InitializeComponent();
        var theme = Palette.Current;
        AddRow("ウィンドウ",theme.Window);
        AddRow("パネル・オーバーレイ",theme.Panel);
        AddRow("通常キー",theme.Key);
        AddRow("アクセント・変更キー",theme.Hex);
        Refresh();
    }

    void AddRow(string name, string hex)
    {
        var row = new DockPanel { Margin = new Thickness(0,10,0,0) };
        var input = new TextBox { Text = hex, MaxLength = 7, Width = 100, FontFamily = new FontFamily("Consolas"),
            Padding = new Thickness(10,0,0,0), VerticalContentAlignment = VerticalAlignment.Center };
        input.SetResourceReference(BackgroundProperty,"PanelBg");
        input.SetResourceReference(ForegroundProperty,"Text");
        input.SetResourceReference(BorderBrushProperty,"Edge");
        input.SetResourceReference(TextBox.CaretBrushProperty,"Text");
        AutomationProperties.SetName(input,name);
        fields.Add(input);
        var sample = new Button { Width = 50, Height = 34, Margin = new Thickness(10,0,0,0),
            Background = new SolidColorBrush(Palette.Parse(hex)), ToolTip = "色を選択" };
        AutomationProperties.SetName(sample,name + "の色を選択");
        sample.Click += (_,_) => {
            var color = ((SolidColorBrush)sample.Background).Color;
            using var picker = new Forms.ColorDialog { FullOpen = true,
                Color = System.Drawing.Color.FromArgb(color.R,color.G,color.B) };
            if (picker.ShowDialog() == Forms.DialogResult.OK)
                input.Text = $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
        };
        input.TextChanged += (_,_) => {
            if (Palette.Valid(input.Text)) sample.Background = new SolidColorBrush(Palette.Parse(input.Text));
            Refresh();
        };
        DockPanel.SetDock(sample,Dock.Right);
        DockPanel.SetDock(input,Dock.Right);
        row.Children.Add(sample);
        row.Children.Add(input);
        row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
        Rows.Children.Add(row);
    }

    void Refresh()
    {
        var values = fields.Select(f => f.Text.ToUpperInvariant()).ToArray();
        Result = values.All(Palette.Valid) ? Palette.CreateCustom(values[0],values[1],values[2],values[3]) : null;
        Commit.IsEnabled = Result is { Compatible: true };
        Hint.Text = Result == null ? "色は #RRGGBB 形式で入力してください。" :
            !Result.Compatible ? "文字を読みやすくするため、ウィンドウとパネルの明るさを近づけてください。" :
            Palette.Custom == null ? "「カスタム」として保存します。" : "保存すると、現在の「カスタム」を上書きします。";
        if (Commit.IsEnabled) Result!.Apply(Resources);
    }

    void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
