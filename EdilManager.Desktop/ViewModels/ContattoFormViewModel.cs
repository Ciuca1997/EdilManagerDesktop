using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EdilManager.Core.DTOs;
using EdilManager.Desktop.Services;
using EdilManager.Infrastructure.Services;

namespace EdilManager.Desktop.ViewModels;

// Modulo di un contatto inserito a mano: nuovo (id nullo) o modifica.
public partial class ContattoFormViewModel : ObservableObject
{
    private readonly ContattoService _service;
    private readonly DialogService _dialogs;
    private readonly int? _id;

    public ContattoFormViewModel(ContattoService service, DialogService dialogs, int? id, ContattoDto? esistente)
    {
        _service = service;
        _dialogs = dialogs;
        _id = id;

        if (esistente is null) return;
        _nome = esistente.Nome;
        _ruolo = esistente.Ruolo ?? string.Empty;
        _email = esistente.Email ?? string.Empty;
        _telefono = esistente.Telefono ?? string.Empty;
        _note = esistente.Note ?? string.Empty;
    }

    public string Titolo => _id is null ? "Nuovo contatto" : "Modifica contatto";

    [ObservableProperty] private string _nome = string.Empty;
    [ObservableProperty] private string _ruolo = string.Empty;
    [ObservableProperty] private string _email = string.Empty;
    [ObservableProperty] private string _telefono = string.Empty;
    [ObservableProperty] private string _note = string.Empty;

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
            var dto = new ContattoDto { Nome = Nome, Ruolo = Ruolo, Email = Email, Telefono = Telefono, Note = Note };
            if (_id is { } id) await _service.AggiornaAsync(id, dto);
            else await _service.CreaAsync(dto);
            _dialogs.Close(true);
        }
        catch (Exception ex)
        {
            AppLog.Error("Salvataggio contatto fallito", ex);
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void Cancel() => _dialogs.Close(false);
}
