using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EdilManager.Desktop.Services;
using EdilManager.Infrastructure.Services;

namespace EdilManager.Desktop.ViewModels;

public sealed class ScartoRow(Scarto scarto)
{
    public string NomeFile { get; } = scarto.NomeFile;
    public string Percorso { get; } = scarto.Percorso;
    public string Motivo { get; } = scarto.Motivo;
    public bool Errore { get; } = scarto.Errore;
    // Se true compare «Importa comunque» (CUP scritto male: la fattura entra senza cantiere).
    public bool Importabile { get; } = scarto.Importabile;
    public string Origine { get; } = scarto.Origine;
    public string DataTesto { get; } = scarto.Data.ToString("dd/MM/yyyy HH:mm", Formats.Italian);
    public string DimensioneTesto { get; } = Dimensione(scarto.Dimensione);
    public string Suggerimento { get; } = $"Originale: {scarto.Origine}";
    // Chiavi di ordinamento delle colonne (valori veri, non il testo mostrato).
    public DateTime DataOrdine { get; } = scarto.Data;
    public long DimensioneOrdine { get; } = scarto.Dimensione;

    private static string Dimensione(long dimensione) => dimensione switch
    {
        < 1024 => $"{dimensione} B",
        < 1024 * 1024 => $"{(dimensione / 1024.0).ToString("0.#", Formats.Italian)} KB",
        _ => $"{(dimensione / 1024.0 / 1024.0).ToString("0.#", Formats.Italian)} MB",
    };

    public bool Corrisponde(string testo) =>
        NomeFile.Contains(testo, StringComparison.OrdinalIgnoreCase) ||
        Motivo.Contains(testo, StringComparison.OrdinalIgnoreCase) ||
        Origine.Contains(testo, StringComparison.OrdinalIgnoreCase);
}

// Pagina «Scarti»: i file che l'importazione non ha potuto leggere, con il motivo. Si possono aprire, mostrare nella cartella
// ed eliminare; sono copie, gli originali (dove li hai presi) non vengono toccati.
public partial class ScartiViewModel : ObservableObject, IReloadable
{
    private readonly ScartiService _service;
    private readonly DialogService _dialogs;
    private readonly INavigationService _nav;
    private readonly FatturaService _fatture;
    private List<ScartoRow> _all = [];

    public ScartiViewModel(ScartiService service, DialogService dialogs, INavigationService nav, FatturaService fatture)
    {
        _service = service;
        _dialogs = dialogs;
        _nav = nav;
        _fatture = fatture;
        _ = ReloadAsync();
    }

    // La pagina si apre dal pulsante «Scarti» della schermata Fatture, che al ritorno aggiorna il numero sul pulsante.
    [RelayCommand]
    private void GoBack() => _nav.Pop();

    public ObservableCollection<ScartoRow> Items { get; } = [];

    public string CartellaTesto => $"Cartella: {_service.Cartella}";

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
    public bool HasItems => _all.Count > 0;    public bool IsEmpty => !IsLoading && !HasError && _all.Count == 0;
    public bool NoResults => !IsLoading && !HasError && _all.Count > 0 && Items.Count == 0;

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    public async Task ReloadAsync()
    {
        IsLoading = true;
        ErrorMessage = null;
        try
        {
            _all = (await Task.Run(_service.Elenco)).Select(s => new ScartoRow(s)).ToList();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            AppLog.Error("Caricamento degli scarti fallito", ex);
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(HasItems));            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(NoResults));
        }
    }

    private void ApplyFilter()
    {
        var testo = SearchText.Trim();
        Items.Clear();
        foreach (var row in testo.Length == 0 ? _all : _all.Where(r => r.Corrisponde(testo))) Items.Add(row);

        RiepilogoElenco = _all.Count switch
        {
            0 => string.Empty,
            1 => "1 file scartato",
            var n when Items.Count == n => $"{n} file scartati",
            var n => $"{Items.Count} di {n} file scartati",
        };
        OnPropertyChanged(nameof(HasItems));        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(NoResults));
    }

    [RelayCommand]
    private async Task ApriAsync(ScartoRow? row)
    {
        if (row is null) return;
        if (!File.Exists(row.Percorso))
        {
            await _dialogs.MessageAsync("File non trovato", "La copia non c'è più nella cartella degli scarti: l'elenco viene aggiornato.");
            await ReloadAsync();
            return;
        }
        await AvviaAsync(new ProcessStartInfo(row.Percorso) { UseShellExecute = true }, "aprire il file");
    }

    // Apre Esplora risorse con il file selezionato.
    [RelayCommand]
    private Task MostraAsync(ScartoRow? row) =>
        row is null
            ? Task.CompletedTask
            : AvviaAsync(new ProcessStartInfo("explorer.exe", $"/select,\"{row.Percorso}\"") { UseShellExecute = true },
                "aprire la cartella");

    [RelayCommand]
    private Task ApriCartellaAsync()
    {
        try
        {
            Directory.CreateDirectory(_service.Cartella);
        }
        catch (Exception ex)
        {
            AppLog.Error($"Creazione della cartella degli scarti fallita: {_service.Cartella}", ex);
            return _dialogs.MessageAsync("Errore", $"Non riesco a creare la cartella: {ex.Message}");
        }
        return AvviaAsync(new ProcessStartInfo(_service.Cartella) { UseShellExecute = true }, "aprire la cartella");
    }

    // Per i file scartati solo per un CUP scritto male: l'utente decide di farli passare. La fattura entra senza cantiere.
    [RelayCommand]
    private async Task ImportaComunqueAsync(ScartoRow? row)
    {
        if (row is null || !row.Importabile) return;
        if (!await _dialogs.ConfirmAsync("Importa comunque",
                $"Importare «{row.NomeFile}» ignorando il CUP scritto male?\n\n{row.Motivo}\n\n" +
                "La fattura entra senza cantiere: potrai assegnarlo dalla schermata Fatture (clic destro).",
                "Importa comunque"))
            return;

        try
        {
            var esito = await _fatture.ImportaScartoAsync(row.NomeFile);
            AppLog.Trace($"SCARTI importato comunque: {row.NomeFile} ({esito.Fornitore} n. {esito.Numero}, " +
                         $"{(esito.Nuova ? "nuova" : "già presente")})");
            var testo = esito.Nuova
                ? $"Fattura importata: {esito.Fornitore}, n. {esito.Numero} del {esito.Data:dd/MM/yyyy}.\nÈ senza cantiere."
                : $"Questa fattura era già presente ({esito.Fornitore}, n. {esito.Numero}): non è stata duplicata.";
            if (esito.Avviso is not null) testo += $"\n\nAttenzione: {esito.Avviso}";
            await _dialogs.MessageAsync("Importazione completata", testo);
        }
        catch (InvalidOperationException ex)
        {
            // Il file non si legge nemmeno senza il CUP (o non c'è più): resta negli scarti con il suo motivo.
            await _dialogs.MessageAsync("Non importata", ex.Message);
        }
        catch (Exception ex)
        {
            AppLog.Error($"Importa comunque fallito: {row.NomeFile}", ex);
            await _dialogs.MessageAsync("Errore", ex.Message);
        }
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task EliminaAsync(ScartoRow? row)
    {
        if (row is null) return;
        if (!await _dialogs.ConfirmAsync("Elimina file scartato",
                $"Eliminare «{row.NomeFile}» dagli scarti?\n\nViene cancellata solo la copia: l'originale resta dov'è ({row.Origine}).",
                "Elimina", destructive: true))
            return;

        try
        {
            await Task.Run(() => _service.Elimina(row.NomeFile));
            AppLog.Trace($"SCARTI eliminato: {row.NomeFile}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error($"Eliminazione dello scarto fallita: {row.Percorso}", ex);
            await _dialogs.MessageAsync("Errore", $"Non riesco a eliminare il file (è aperto in un altro programma?): {ex.Message}");
        }
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task EliminaTuttiAsync()
    {
        if (_all.Count == 0) return;
        if (!await _dialogs.ConfirmAsync("Svuota gli scarti",
                $"Eliminare tutti i {_all.Count} file scartati?\n\nVengono cancellate solo le copie: gli originali restano dove sono.\n" +
                "Se li importi di nuovo e vengono scartati ancora, ricompaiono qui.",
                "Elimina tutti", destructive: true))
            return;

        try
        {
            var eliminati = await Task.Run(_service.EliminaTutti);
            AppLog.Trace($"SCARTI svuotati: {eliminati} file eliminati");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Svuotamento degli scarti fallito", ex);
            await _dialogs.MessageAsync("Errore", $"Non sono riuscito a eliminare tutti i file: {ex.Message}");
        }
        await ReloadAsync();
    }

    private async Task AvviaAsync(ProcessStartInfo info, string azione)
    {
        try
        {
            Process.Start(info);
        }
        catch (Exception ex)
        {
            AppLog.Error($"Impossibile {azione}: {info.FileName} {info.Arguments}", ex);
            await _dialogs.MessageAsync("Errore", $"Non riesco a {azione}: {ex.Message}");
        }
    }
}
