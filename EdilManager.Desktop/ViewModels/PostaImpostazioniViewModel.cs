using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EdilManager.Desktop.Services;
using EdilManager.Infrastructure.Services;

namespace EdilManager.Desktop.ViewModels;

public sealed record OpzioneSicurezza(string Testo, SicurezzaPosta Valore);

// La scheda «Posta elettronica» delle Impostazioni: dati per spedire mail dall'app (server SMTP, mittente, password).
// Il modulo si salva con «Salva»; «Invia mail di prova» usa i dati scritti nel modulo anche se non ancora salvati.
public partial class PostaImpostazioniViewModel : ObservableObject
{
    private readonly PostaService _posta;
    private readonly DialogService _dialogs;

    public PostaImpostazioniViewModel(PostaService posta, DialogService dialogs)
    {
        _posta = posta;
        _dialogs = dialogs;
        _sicurezza = OpzioniSicurezza[0];
        Carica(posta.GetConfigurazione());
    }

    public IReadOnlyList<OpzioneSicurezza> OpzioniSicurezza { get; } =
    [
        new("SSL/TLS (porta 465)", SicurezzaPosta.Ssl),
        new("STARTTLS (porta 587)", SicurezzaPosta.StartTls),
    ];

    // Il PasswordBox di WPF non si collega ai dati: la View gli chiede di svuotarsi dopo il salvataggio.
    public event Action? PasswordDaSvuotare;

    [ObservableProperty] private string _indirizzoMittente = string.Empty;
    [ObservableProperty] private string _nomeMittente = string.Empty;
    [ObservableProperty] private string _utente = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RiepilogoServer))]
    private string _server = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RiepilogoServer))]
    private string _porta = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RiepilogoServer))]
    private OpzioneSicurezza _sicurezza;

    // Solo ciò che l'utente scrive ora; la password già salvata non torna mai nell'interfaccia.
    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SuggerimentoPassword))]
    private bool _passwordSalvata;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InviaProvaCommand), nameof(SalvaCommand), nameof(RimuoviCommand))]
    [NotifyPropertyChangedFor(nameof(NonOccupato))]
    private bool _occupato;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEsito))]
    private string? _esito;

    [ObservableProperty]
    private bool _esitoPositivo;

    // C'è qualcosa di salvato che si può togliere.
    [ObservableProperty]
    private bool _haConfigurazione;

    public bool NonOccupato => !Occupato;
    public bool HasEsito => !string.IsNullOrEmpty(Esito);
    public string SuggerimentoPassword => PasswordSalvata ? "Password (già salvata: scrivila solo per cambiarla)" : "Password *";
    public string RiepilogoServer => $"Server: {(Server.Length > 0 ? Server : "non indicato")} · porta {Porta} · {Sicurezza.Testo.Split(' ')[0]}";

    // Cambiando il tipo di sicurezza si porta con sé la porta più comune, se non era stata personalizzata.
    partial void OnSicurezzaChanged(OpzioneSicurezza value)
    {
        if (value.Valore == SicurezzaPosta.StartTls && Porta.Trim() == "465") Porta = "587";
        else if (value.Valore == SicurezzaPosta.Ssl && Porta.Trim() == "587") Porta = "465";
    }

    private void Carica(PostaImpostazioni c)
    {
        IndirizzoMittente = c.IndirizzoMittente ?? string.Empty;
        NomeMittente = c.NomeMittente ?? string.Empty;
        Utente = c.Utente ?? string.Empty;
        Server = c.Server ?? string.Empty;
        // Prima la sicurezza, poi la porta: cambiare la sicurezza porta con sé la porta più comune (OnSicurezzaChanged) e
        // sovrascriverebbe quella salvata (per esempio STARTTLS con una porta 465 personalizzata).
        Sicurezza = OpzioniSicurezza.First(o => o.Valore == c.Sicurezza);
        Porta = c.Porta.ToString();
        PasswordSalvata = c.HasPassword;
        HaConfigurazione = c.HasPassword || !string.IsNullOrEmpty(c.IndirizzoMittente);
    }

    private PostaImpostazioni LeggiModulo()
    {
        if (!int.TryParse(Porta.Trim(), out var porta))
            throw new InvalidOperationException("La porta deve essere un numero da 1 a 65535.");

        return new PostaImpostazioni
        {
            IndirizzoMittente = IndirizzoMittente,
            NomeMittente = NomeMittente,
            Utente = Utente,
            Server = Server,
            Porta = porta,
            Sicurezza = Sicurezza.Valore,
        };
    }

    private void MostraEsito(string testo, bool positivo)
    {
        Esito = testo;
        EsitoPositivo = positivo;
    }

    [RelayCommand(CanExecute = nameof(NonOccupato))]
    private void Salva()
    {
        Esito = null;
        try
        {
            _posta.SalvaConfigurazione(LeggiModulo(), Password);
            AppLog.Trace($"POSTA impostazioni salvate: mittente {IndirizzoMittente.Trim()}, server {Server.Trim()}:{Porta.Trim()}");
            Password = string.Empty;
            PasswordDaSvuotare?.Invoke();
            PasswordSalvata = true;
            HaConfigurazione = true;
            MostraEsito("Impostazioni salvate.", true);
        }
        catch (InvalidOperationException ex)
        {
            MostraEsito(ex.Message, false);
        }
        catch (Exception ex)
        {
            AppLog.Error("Salvataggio delle impostazioni della posta fallito", ex);
            MostraEsito($"Non riesco a salvare le impostazioni: {ex.Message}", false);
        }
    }

    [RelayCommand(CanExecute = nameof(NonOccupato))]
    private async Task InviaProvaAsync()
    {
        Esito = null;
        Occupato = true;
        try
        {
            var configurazione = LeggiModulo();
            await _posta.InviaProvaAsync(configurazione, Password);
            AppLog.Trace($"POSTA prova di invio riuscita: {configurazione.IndirizzoMittente?.Trim()} via {configurazione.Server?.Trim()}:{configurazione.Porta}");
            MostraEsito(
                $"Mail di prova inviata a {configurazione.IndirizzoMittente?.Trim()}. Controlla la posta (anche la cartella Spam): " +
                "se è arrivata, l'invio funziona. Se non lo hai ancora fatto, premi «Salva».", true);
        }
        catch (InvalidOperationException ex)
        {
            AppLog.Trace($"POSTA prova di invio non riuscita: {ex.Message}");
            MostraEsito(ex.Message, false);
        }
        catch (Exception ex)
        {
            AppLog.Error("Prova di invio della posta fallita", ex);
            MostraEsito($"Invio non riuscito: {ex.Message}", false);
        }
        finally
        {
            Occupato = false;
        }
    }

    // Precompila server, porta e sicurezza per Libero (che è già il valore iniziale: serve dopo averli cambiati).
    [RelayCommand]
    private void UsaLibero()
    {
        Server = PostaImpostazioni.ServerPredefinito;
        Sicurezza = OpzioniSicurezza[0];
        Porta = PostaImpostazioni.PortaPredefinita.ToString();
        Utente = string.Empty;
    }

    [RelayCommand(CanExecute = nameof(NonOccupato))]
    private async Task RimuoviAsync()
    {
        if (!await _dialogs.ConfirmAsync("Rimuovi impostazioni posta",
                "Verranno cancellati l'indirizzo, il server e la password salvata. Per spedire di nuovo dovrai reinserirli.",
                "Rimuovi", destructive: true))
            return;

        try
        {
            _posta.RimuoviConfigurazione();
            AppLog.Trace("POSTA impostazioni rimosse");
            Password = string.Empty;
            PasswordDaSvuotare?.Invoke();
            Carica(new PostaImpostazioni());
            HaConfigurazione = false;
            MostraEsito("Impostazioni rimosse.", true);
        }
        catch (Exception ex)
        {
            AppLog.Error("Rimozione delle impostazioni della posta fallita", ex);
            MostraEsito($"Non riesco a rimuovere le impostazioni: {ex.Message}", false);
        }
    }
}
