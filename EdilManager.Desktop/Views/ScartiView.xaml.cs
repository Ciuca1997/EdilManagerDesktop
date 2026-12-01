using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using EdilManager.Desktop.ViewModels;

namespace EdilManager.Desktop.Views;

public partial class ScartiView : UserControl
{
    public ScartiView() => InitializeComponent();

    // Doppio clic sulla riga = apri il file; il doppio clic sui pulsanti della riga non deve contare.
    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject origine && DentroUnPulsante(origine)) return;
        if (sender is DataGridRow { Item: ScartoRow row } && DataContext is ScartiViewModel vm)
            vm.ApriCommand.Execute(row);
    }

    private static bool DentroUnPulsante(DependencyObject elemento)
    {
        for (var d = elemento; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is ButtonBase) return true;
        return false;
    }
}
