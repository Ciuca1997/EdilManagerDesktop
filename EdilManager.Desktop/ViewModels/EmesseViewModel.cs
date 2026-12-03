using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EdilManager.Core;
using EdilManager.Core.DTOs;
using EdilManager.Desktop.Services;
using EdilManager.Infrastructure.Services;

namespace EdilManager.Desktop.ViewModels;

public sealed class EmessaRow(FatturaListDto dto)
{
    public int Id { get; } = dto.Id;
    public string Data { get; } = dto.DataDocumento.ToString("dd/MM/yyyy");
    public string Numero { get; } = dto.NumeroDocumento;
    // Il cliente si legge dal file: se la fattura è stata importata prima che esistesse questa pagina manca fino alla reimportazione.
    public string Cliente { get; } = string.IsNullOrWhiteSpace(dto.Cliente) ? "(cliente non indicato)" : dto.Cliente;
    public string Tipo { get; } = dto.TipoDocumento;
    public decimal TotaleConSegno { get; } = Documenti.ConSegno(dto.TipoDocumento, dto.TotaleDocumento);
    public string Totale => TotaleConSegno.ToString("N2", Formats.Italian) + " €";
    // Chiave di ordinamento della colonna Data (non il testo mostrato, che ordinerebbe 01/12/2025 dopo 01/02/2026).
    public DateOnly DataOrdine { get; } = dto.DataDocumento;

    public bool Corrisponde(string testo) =>
        Cliente.Contains(testo, StringComparison.OrdinalIgnoreCase) ||
        Numero.Contains(testo, StringComparison.OrdinalIgnoreCase) ||
        Data.Contains(testo, StringComparison.OrdinalIgnoreCase);
}

// Pagina «Emesse»: le fatture emesse dall'azienda stessa (il cedente ha la P.IVA dell'azienda). Non sono costi: restano fuori da
// elenco fatture, dashboard, fornitori e cantieri. Per ora si possono solo vedere (e aprire il dettaglio).
public partial class EmesseViewModel : ObservableObject, IReloadable
{
    private readonly FatturaService _service;
    private readonly DetailOpener _opener;
    private readonly INavigationService _nav;
    private List<EmessaRow> _all = [];

    public EmesseViewModel(FatturaService service, DetailOpener opener, INavigationService nav)
    {
        _service = service;
        _opener = opener;
        _nav = nav;
        _ = ReloadAsync();
    }

    public ObservableCollection<EmessaRow> Items { get; } = [];

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(NoResults))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(NoResults), nameof(HasError))]
    private string? _errorMessage;

    [ObservableProperty]
    private string _riepilogoElenco = string.Empty;

    public bool HasError => ErrorMessage is not null;
    public bool IsEmpty => !IsLoading && !HasError && _all.Count == 0;
    public bool NoResults => !IsLoading && !HasError && _all.Count > 0 && Items.Count == 0;

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    public async Task ReloadAsync()
    {
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            _all = (await _service.GetEmesseAsync()).Select(d => new EmessaRow(d)).ToList();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            AppLog.Error("Caricamento delle fatture emesse fallito", ex);
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(NoResults));
        }
    }

    private void ApplyFilter()
    {
        var testo = SearchText.Trim();
        Items.Clear();
        foreach (var row in testo.Length == 0 ? _all : _all.Where(r => r.Corrisponde(testo))) Items.Add(row);

        RiepilogoElenco = Items.Count == 0
            ? string.Empty
            : $"{Items.Count} {(Items.Count == 1 ? "fattura emessa" : "fatture emesse")} · totale {Items.Sum(r => r.TotaleConSegno).ToString("N2", Formats.Italian)} €";
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(NoResults));
    }

    [RelayCommand]
    private void GoBack() => _nav.Pop();

    [RelayCommand]
    private Task OpenAsync(EmessaRow? row) => row is null ? Task.CompletedTask : _opener.OpenFatturaAsync(row.Id);
}
