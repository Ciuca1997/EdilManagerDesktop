using System.Windows;
using System.Windows.Controls;
using EdilManager.Desktop.ViewModels;

namespace EdilManager.Desktop.Views;

public partial class ImpostazioniView : UserControl
{
    public ImpostazioniView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    // Il PasswordBox non si può collegare ai dati (per sicurezza WPF non espone Password come proprietà di binding):
    // la password passa al ViewModel a ogni modifica, e il ViewModel può chiedere di svuotare il campo.
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ImpostazioniViewModel vecchio) vecchio.Posta.PasswordDaSvuotare -= SvuotaPassword;
        if (e.NewValue is ImpostazioniViewModel nuovo) nuovo.Posta.PasswordDaSvuotare += SvuotaPassword;
    }

    private void SvuotaPassword() => PasswordPosta.Clear();

    private void OnPasswordPostaChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is ImpostazioniViewModel vm) vm.Posta.Password = PasswordPosta.Password;
    }
}
