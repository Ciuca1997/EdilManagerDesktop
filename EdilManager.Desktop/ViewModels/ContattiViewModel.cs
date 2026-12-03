using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EdilManager.Core.DTOs;
using EdilManager.Desktop.Services;
using EdilManager.Infrastructure.Services;

namespace EdilManager.Desktop.ViewModels;

public sealed class ContattoRow(RubricaVoceDto dto)
{
    public OrigineContatto Origine { get; } = dto.Origine;
    public int Id { get; } = dto.Id;
    public string Nome { get; } = dto.Nome;
    public string Dettaglio { get; } = dto.Dettaglio ?? string.Empty;
    public string Email { get; } = dto.Email ?? string.Empty;
    public string Telefono { get; } = dto.Telefono ?? string.Empty;
    public string Note { get; } = dto.Note ?? string.Empty;

    public bool IsFornitore => Origine == OrigineContatto.Fornitore;
    public bool IsManuale => Origine == OrigineContatto.Manuale;
    public bool HasEmail => Email.Length > 0;
    public bool NoEmail => Email.Length == 0;
    public bool HasTelefono => Telefono.Length > 0;
    public bool HasDettaglio => Dettaglio.Length > 0;
    public string Icona => IsFornitore ? "StorefrontOutline" : "AccountOutline";
    public string ModificaTooltip => IsFornitore ? "Modifica email e telefono" : "Modifica";
    public string AperturaTooltip => IsFornitore ? "Doppio clic per aprire il fornitore" : "Doppio clic per modificare";

    public bool Corrisponde(string testo) =>
        Nome.Contains(testo, StringComparison.OrdinalIgnoreCase) ||
        Dettaglio.Contains(testo, StringComparison.OrdinalIgnoreCase) ||
        Email.Contains(testo, StringComparison.OrdinalIgnoreCase) ||
        Telefono.Contains(testo, StringComparison.OrdinalIgnoreCase);
}

public sealed record FiltroContatti(string Testo, Func<ContattoRow, bool> Accetta);

// La rubrica: contatti inseriti a mano (commercialista, consulenti...) e fornitori, con email e telefono.
public partial class ContattiViewModel : ObservableObject, IReloadable
{
    private readonly ContattoService _service;
    private readonly FornitoreService _fornitori;
    private readonly DialogService _dialogs;
    private readonly DetailOpener _opener;
    private List<ContattoRow> _all = [];

    public ContattiViewModel(ContattoService service, FornitoreService fornitori, DialogService dialogs, DetailOpener opener)
    {
        _service = service;
        _fornitori = fornitori;
        _dialogs = dialogs;
        _opener = opener;
        _filtro = Filtri[0];
        _ = ReloadAsync();
    }

    public IReadOnlyList<FiltroContatti> Filtri { get; } =
    [
        new("Tutti", _ => true),
        new("Miei contatti", r => r.IsManuale),
        new("Fornitori", r => r.IsFornitore),
    ];

    public ObservableCollection<ContattoRow> Items { get; } = [];

    [ObservableProperty]
    private FiltroContatti _filtro;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(NoResults))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(NoResults), nameof(HasError))]
    private string? _errorMessage;

    public bool HasError => ErrorMessage is not null;
    public bool IsEmpty => !IsLoading && !HasError && _all.Count == 0;
    public bool NoResults => !IsLoading && !HasError && _all.Count > 0 && Items.Count == 0;

    [ObservableProperty]
    private string _riepilogo = string.Empty;

    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnFiltroChanged(FiltroContatti value) => ApplyFilter();

    public async Task ReloadAsync()
    {
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            _all = (await _service.GetRubricaAsync()).Select(d => new ContattoRow(d)).ToList();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            AppLog.Error("Caricamento contatti fallito", ex);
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
        foreach (var row in _all.Where(r => Filtro.Accetta(r) && (testo.Length == 0 || r.Corrisponde(testo))))
            Items.Add(row);

        var manuali = _all.Count(r => r.IsManuale);
        var fornitori = _all.Count - manuali;
        Riepilogo = $"{manuali} {(manuali == 1 ? "contatto" : "contatti")} · {fornitori} {(fornitori == 1 ? "fornitore" : "fornitori")}";
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(NoResults));
    }

    [RelayCommand]
    private async Task NewAsync()
    {
        var form = new ContattoFormViewModel(_service, _dialogs, null, null);
        if (await _dialogs.ShowAsync(form) is true) await ReloadAsync();
    }

    // Doppio clic: un contatto si modifica, un fornitore si apre nel suo dettaglio.
    [RelayCommand]
    private Task OpenAsync(ContattoRow row) => row.IsFornitore ? _opener.OpenFornitoreAsync(row.Id) : EditAsync(row);

    [RelayCommand]
    private async Task EditAsync(ContattoRow row)
    {
        try
        {
            if (row.IsFornitore)
            {
                var form = new RecapitiFornitoreViewModel(_fornitori, _dialogs, row.Id, row.Nome, row.Email, row.Telefono);
                if (await _dialogs.ShowAsync(form) is true) await ReloadAsync();
                return;
            }

            var contatto = await _service.GetAsync(row.Id);
            if (contatto is null)
            {
                await ReloadAsync();
                return;
            }
            var modulo = new ContattoFormViewModel(_service, _dialogs, row.Id, contatto);
            if (await _dialogs.ShowAsync(modulo) is true) await ReloadAsync();
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(ex);
        }
    }

    [RelayCommand]
    private async Task DeleteAsync(ContattoRow row)
    {
        if (row.IsFornitore) return;
        if (!await _dialogs.ConfirmAsync("Elimina contatto", $"Eliminare {row.Nome}?", "Elimina", destructive: true))
            return;

        try
        {
            await _service.EliminaAsync(row.Id);
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(ex);
        }
    }

    private Task ShowErrorAsync(Exception ex)
    {
        AppLog.Error("Operazione contatti fallita", ex);
        return _dialogs.MessageAsync("Errore", ex.Message);
    }
}
