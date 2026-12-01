using System.Windows.Controls;
using System.Windows.Input;
using EdilManager.Desktop.ViewModels;

namespace EdilManager.Desktop.Views;

public partial class EmesseView : UserControl
{
    public EmesseView() => InitializeComponent();

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGridRow { Item: EmessaRow row } && DataContext is EmesseViewModel vm)
            vm.OpenCommand.Execute(row);
    }
}
