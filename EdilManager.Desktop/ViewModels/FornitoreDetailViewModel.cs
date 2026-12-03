using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EdilManager.Core.DTOs;
using EdilManager.Desktop.Services;
using EdilManager.Infrastructure.Services;

namespace EdilManager.Desktop.ViewModels;

public partial class FornitoreDetailViewModel : ObservableObject
{
    private readonly INavigationService _nav;
    private readonly DetailOpener _opener;
    private readonly FornitoreService _fornitori;
    private readonly DialogService _dialogs;
    private readonly int _id;

    public FornitoreDetailViewModel(FornitoreDetailDto fornitore, INavigationService nav, DetailOpener opener,
        ImpostazioniService impostazioni, FornitoreService fornitori, DialogService dialogs)
    {
        _nav = nav;
        _opener = opener;
        _fornitori = fornitori;
        _dialogs = dialogs;
        _id = fornitore.Id;

        Titolo = fornitore.Denominazione;
        PartitaIva = fornitore.PartitaIva;
        CodiceFiscale = fornitore.CodiceFiscale ?? string.Empty;
        Indirizzo = FatturaDetailViewModel.FormattaIndirizzo(fornitore);
        _email = fornitore.Email ?? string.Empty;
        _telefono = fornitore.Telefono ?? string.Empty;

        var giorni = impostazioni.Corrente.GiorniScadenzaPredefiniti;
        var oggi = DateOnly.FromDateTime(DateTime.Today);
        Fatture = fornitore.Fatture.Select(f => new FatturaRow(f, giorni, oggi)).ToList();
        FattureText = Fatture.Count switch { 0 => "Nessuna fattura", 1 => "1 fattura", var n => $"{n} fatture" };
        Totale = fornitore.TotaleFatture.ToString("N2", Formats.Italian) + " €";
    }

    public string Titolo { get; }
    public string PartitaIva { get; }
    public string CodiceFiscale { get; }
    public string Indirizzo { get; }

    // Email e telefono si possono correggere a mano (il resto dell'anagrafica viene dalle fatture).
    [ObservableProperty] private string _email;
    [ObservableProperty] private string _telefono;

    public string FattureText { get; }
    public string Totale { get; }
    public IReadOnlyList<FatturaRow> Fatture { get; }
    public bool HasFatture => Fatture.Count > 0;
    public bool NoFatture => Fatture.Count == 0;

    [RelayCommand]
    private void GoBack() => _nav.Pop();

    [RelayCommand]
    private async Task EditRecapitiAsync()
    {
        var form = new RecapitiFornitoreViewModel(_fornitori, _dialogs, _id, Titolo, Email, Telefono);
        if (await _dialogs.ShowAsync(form) is not true) return;

        try
        {
            if (await _fornitori.GetByIdAsync(_id) is not { } aggiornato) return;
            Email = aggiornato.Email ?? string.Empty;
            Telefono = aggiornato.Telefono ?? string.Empty;
        }
        catch (Exception ex)
        {
            AppLog.Error("Rilettura dei recapiti del fornitore fallita", ex);
            await _dialogs.MessageAsync("Errore", ex.Message);
        }
    }

    [RelayCommand]
    private Task OpenFatturaAsync(FatturaRow row) => _opener.OpenFatturaAsync(row.Id);
}
