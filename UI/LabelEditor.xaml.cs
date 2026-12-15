using System.Windows;

public partial class LabelEditor : Window
{
    readonly string fallback;
    internal string? Result { get; private set; }

    internal LabelEditor(Layout layout, int layer, int index)
    {
        InitializeComponent();
        fallback = layout.DefaultLabel(layer,index);
        KeyInfo.Text = $"レイヤー {layer}　·　{layout.Code(layout.BaseLayer,index)} キー　·　{layout.Code(layer,index)}";
        DefaultText.Text = $"既定の表示名　{fallback}";
        Input.Text = layout.Assignment(layer,index);
        Loaded += (_,_) => { Input.Focus(); Input.SelectAll(); };
    }

    void Validate(object sender, RoutedEventArgs e)
    {
        if (Confirm != null) Confirm.IsEnabled = !string.IsNullOrWhiteSpace(Input.Text);
    }

    void Restore(object sender, RoutedEventArgs e)
    {
        Input.Text = fallback;
        Input.Focus();
        Input.SelectAll();
    }

    void Apply(object sender, RoutedEventArgs e)
    {
        var text = Input.Text.Trim();
        Result = text == fallback ? null : text;
        DialogResult = true;
    }
}
