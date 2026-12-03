using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EdilManager.Core.DTOs;
using EdilManager.Desktop.Services;
using EdilManager.Infrastructure.Services;

namespace EdilManager.Desktop.ViewModels;

public sealed record DestinatarioOption(OrigineContatto Origine, int Id, string Nome, string Email)
{
    public string Testo => Origine == OrigineContatto.Fornitore ? $"{Nome} (fornitore) — {Email}" : $"{Nome} — {Email}";
}

public sealed class AllegatoVoce(AllegatoPosta dati)
{
    public AllegatoPosta Dati { get; } = dati;
    public string Nome => Dati.NomeFile;
    public string Dimensione => Dati.Contenuto.Length switch
    {
        < 1024 => $"{Dati.Contenuto.Length} byte",
        < 1024 * 1024 => $"{Dati.Contenuto.Length / 1024.0:0.#} KB".Replace('.', ','),
        var n => $"{n / 1024.0 / 1024.0:0.#} MB".Replace('.', ','),
    };
}

// Dialogo di invio di una mail con allegati, riutilizzabile da qualsiasi schermata. Ogni funzione ha un codice (FunzioniPosta):
// la prima volta il destinatario si sceglie tra i contatti con un'email, poi viene riproposto l'ultimo usato per quella funzione
// (cambiandolo, la volta dopo si riparte dal nuovo). Si chiude con il DestinatarioOption scelto se la mail è partita, con null se annullato.
public partial class InviaMailViewModel : ObservableObject
{
    private readonly PostaService _posta;
    private readonly ContattoService _contatti;
    private readonly DialogService _dialogs;
    private readonly string _funzione;
    private CancellationTokenSource? _invio;

    private InviaMailViewModel(PostaService posta, ContattoService contatti, DialogService dialogs, string funzione, string titolo,
        string oggetto, string testo, IReadOnlyList<DestinatarioOption> destinatari, IEnumerable<AllegatoPosta> allegati)
    {
        _posta = posta;
        _contatti = contatti;
        _dialogs = dialogs;
        _funzione = funzione;
        Titolo = titolo;
        _oggetto = oggetto;
        _testo = testo;
        Destinatari = destinatari;
        foreach (var allegato in allegati) Allegati.Add(new AllegatoVoce(allegato));

        var configurazione = posta.GetConfigurazione();
        Mittente = string.IsNullOrWhiteSpace(configurazione.NomeMittente)
            ? $"Da: {configurazione.IndirizzoMittente}"
            : $"Da: {configurazione.NomeMittente} <{configurazione.IndirizzoMittente}>";
    }

    // Legge i contatti e l'ultimo destinatario di questa funzione, così il dialogo si apre già completo.
    public static async Task<InviaMailViewModel> CreaAsync(PostaService posta, ContattoService contatti, DialogService dialogs,
        string funzione, string titolo, string oggetto, string testo, IEnumerable<AllegatoPosta> allegati)
    {
        var destinatari = (await contatti.GetDestinatariAsync())
            .Select(v => new DestinatarioOption(v.Origine, v.Id, v.Nome, v.Email!.Trim()))
            .ToList();
        var ultimo = await contatti.GetUltimoDestinatarioAsync(funzione);

        var vm = new InviaMailViewModel(posta, contatti, dialogs, funzione, titolo, oggetto, testo, destinatari, allegati);
        if (ultimo is not null)
        {
            vm.Destinatario = destinatari.FirstOrDefault(d => d.Origine == ultimo.Origine && d.Id == ultimo.Id);
            vm.NotaDestinatario = vm.Destinatario is null ? vm.NotaDestinatario
                : "Proposto l'ultimo destinatario usato per questo invio: puoi sceglierne un altro.";
        }
        PuliziaTemporanei();
        return vm;
    }

    public string Titolo { get; }
    public string Mittente { get; }
    public IReadOnlyList<DestinatarioOption> Destinatari { get; }
    public ObservableCollection<AllegatoVoce> Allegati { get; } = [];

    public bool HasAllegati => Allegati.Count > 0;
    public bool HasDestinatari => Destinatari.Count > 0;
    public bool NoDestinatari => Destinatari.Count == 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InviaCommand))]
    private DestinatarioOption? _destinatario;

    [ObservableProperty]
    private string _notaDestinatario = "Scegli il destinatario: la prossima volta ti verrà riproposto.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InviaCommand))]
    private string _oggetto;

    [ObservableProperty]
    private string _testo;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InviaCommand))]
    [NotifyPropertyChangedFor(nameof(NonOccupato), nameof(TestoAnnulla))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool NonOccupato => !IsBusy;
    public string TestoAnnulla => IsBusy ? "Interrompi" : "Annulla";

    // Cambiando destinatario la nota «proposto l'ultimo usato» non vale più.
    partial void OnDestinatarioChanged(DestinatarioOption? value)
    {
        if (value is not null) NotaDestinatario = "Dalla prossima volta ti verrà riproposto questo destinatario.";
    }

    private bool PuoInviare() => !IsBusy && Destinatario is not null && !string.IsNullOrWhiteSpace(Oggetto);

    [RelayCommand(CanExecute = nameof(PuoInviare))]
    private async Task InviaAsync()
    {
        if (Destinatario is not { } destinatario) return;

        ErrorMessage = null;
        IsBusy = true;
        _invio = new CancellationTokenSource();
        var inviata = false;
        try
        {
            var messaggio = new MessaggioPosta { Oggetto = Oggetto.Trim(), Testo = Testo };
            messaggio.Destinatari.Add(destinatario.Email);
            foreach (var allegato in Allegati) messaggio.Allegati.Add(allegato.Dati);

            await _posta.InviaAsync(messaggio, _invio.Token);
            AppLog.Trace($"POSTA mail inviata ({_funzione}) a {destinatario.Email}, {Allegati.Count} allegati");

            // Ricordare il destinatario è un di più: se non riesce la mail è comunque partita.
            try
            {
                await _contatti.RicordaDestinatarioAsync(_funzione, destinatario.Origine, destinatario.Id);
            }
            catch (Exception ex)
            {
                AppLog.Error("Salvataggio dell'ultimo destinatario fallito", ex);
            }

            inviata = true;
        }
        catch (OperationCanceledException)
        {
            AppLog.Trace($"POSTA invio interrotto dall'utente ({_funzione})");
            ErrorMessage = "Invio interrotto. Se la mail era già partita potrebbe essere arrivata comunque.";
        }
        catch (InvalidOperationException ex)
        {
            AppLog.Trace($"POSTA invio non riuscito ({_funzione}): {ex.Message}");
            ErrorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            AppLog.Error($"Invio della mail fallito ({_funzione})", ex);
            ErrorMessage = $"Invio non riuscito: {ex.Message}";
        }
        finally
        {
            _invio?.Dispose();
            _invio = null;
            IsBusy = false;
        }

        // La chiusura sta fuori dal try: un problema qui non deve passare per «invio non riuscito» quando la mail è già partita.
        if (!inviata) return;
        PuliziaTemporanei();
        _dialogs.Close(destinatario);
    }

    // Durante l'invio interrompe; altrimenti chiude il dialogo.
    [RelayCommand]
    private void Annulla()
    {
        if (IsBusy)
        {
            _invio?.Cancel();
            return;
        }

        PuliziaTemporanei();
        _dialogs.Close(null);
    }

    // Per controllare l'allegato prima di spedirlo: lo si salva in una cartella temporanea e lo si apre.
    [RelayCommand]
    private void ApriAllegato(AllegatoVoce allegato)
    {
        try
        {
            var cartella = CartellaTemporanea();
            Directory.CreateDirectory(cartella);
            var percorso = Path.Combine(cartella, string.Concat(allegato.Nome.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c)));
            File.WriteAllBytes(percorso, allegato.Dati.Contenuto);
            Process.Start(new ProcessStartInfo(percorso) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error("Apertura dell'allegato fallita", ex);
            ErrorMessage = $"Non riesco ad aprire l'allegato: {ex.Message}";
        }
    }

    private static string CartellaTemporanea() => Path.Combine(Path.GetTempPath(), "EdilManager-allegati");

    // Le anteprime dei fogli presenze contengono dati dei dipendenti: non devono restare nella cartella temporanea.
    private static void PuliziaTemporanei()
    {
        try
        {
            var cartella = CartellaTemporanea();
            if (!Directory.Exists(cartella)) return;
            foreach (var file in Directory.EnumerateFiles(cartella))
            {
                try { File.Delete(file); }
                catch (IOException) { /* aperto in un altro programma: si riproverà la volta dopo */ }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Trace($"POSTA pulizia dei file temporanei non riuscita: {ex.Message}");
        }
    }
}
