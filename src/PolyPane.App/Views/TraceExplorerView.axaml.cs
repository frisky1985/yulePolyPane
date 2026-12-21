using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace PolyPane.App.Views;

public sealed partial class TraceExplorerView : UserControl
{
    public TraceExplorerView()
    {
        InitializeComponent();
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
