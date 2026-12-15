using System;
using System.Windows;

public partial class PlacementEditor : Window
{
    internal Action<Placement>? Saved;
    internal readonly PlacementPanel Panel;

    internal PlacementEditor(Placement settings, Func<Layout?> source)
    {
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 12);
        Host.Content = Panel = new PlacementPanel(settings, source);
    }

    void TryDisplay(object sender,RoutedEventArgs e) => Panel.ShowTrial();
    void Restore(object sender,RoutedEventArgs e) => Panel.Restore();
    void Cancel(object sender,RoutedEventArgs e) => Close();
    void Apply(object sender,RoutedEventArgs e)
    {
        var options = Panel.Current;
        try { options.Save(); }
        catch (Exception ex) { Panel.Info.Text = $"保存できませんでした。{ex.Message}"; return; }
        Saved?.Invoke(options);
        Close();
    }
}
