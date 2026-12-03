using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EdilManager.Desktop.Services;
using EdilManager.Infrastructure.Services;

namespace EdilManager.Desktop.ViewModels;

// Modifica di email e telefono di un fornitore: il resto dell'anagrafica viene dalle fatture e non si cambia.
public partial class RecapitiFornitoreViewModel : ObservableObject
{
    private readonly FornitoreService _service;
    private readonly DialogService _dialogs;
    private readonly int _id;

    public RecapitiFornitoreViewModel(FornitoreService service, DialogService dialogs, int id, string denominazione,
        string? email, string? telefono)
    {
        _service = service;
        _dialogs = dialogs;
        _id = id;
        Denominazione = denominazione;
        _email = email ?? string.Empty;
        _telefono = telefono ?? string.Empty;
    }

    public string Denominazione { get; }

    [ObservableProperty] private string _email;
    [ObservableProperty] private string _telefono;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    [RelayCommand]
    private async Task SaveAsync()
    {
        ErrorMessage = null;
        try
        {
            await _service.AggiornaContattiAsync(_id, Email, Telefono);
            _dialogs.Close(true);
        }
        catch (Exception ex)
        {
            AppLog.Error("Salvataggio recapiti fornitore fallito", ex);
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void Cancel() => _dialogs.Close(false);
}
