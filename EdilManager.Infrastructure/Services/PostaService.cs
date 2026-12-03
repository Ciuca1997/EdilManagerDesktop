using System.Net.Sockets;
using System.Runtime.Versioning;
using EdilManager.Core;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace EdilManager.Infrastructure.Services;

public sealed record AllegatoPosta(string NomeFile, byte[] Contenuto)
{
    public static AllegatoPosta DaFile(string percorso) => new(Path.GetFileName(percorso), File.ReadAllBytes(percorso));
}

public class MessaggioPosta
{
    public List<string> Destinatari { get; } = [];
    public string Oggetto { get; set; } = string.Empty;
    public string Testo { get; set; } = string.Empty;
    public List<AllegatoPosta> Allegati { get; } = [];
}

// Invio della posta dall'app via SMTP (MailKit). I dati del server e la password cifrata stanno nelle impostazioni.
// Ogni errore di rete o del server torna come InvalidOperationException con un messaggio leggibile (l'originale è nell'inner).
[SupportedOSPlatform("windows")]
public class PostaService
{
    private const int TimeoutMillisecondi = 30_000;

    private readonly ImpostazioniService _impostazioni;
    private readonly Func<SmtpClient> _creaClient;

    public PostaService(ImpostazioniService impostazioni) : this(impostazioni, () => new SmtpClient())
    {
    }

    // Il costruttore con la fabbrica del client serve alle prove (server finto con certificato di prova).
    public PostaService(ImpostazioniService impostazioni, Func<SmtpClient> creaClient)
    {
        _impostazioni = impostazioni;
        _creaClient = creaClient;
    }

    // Le impostazioni salvate, con la password ancora cifrata (se serve sapere solo se c'è: HasPassword).
    public PostaImpostazioni GetConfigurazione() => _impostazioni.Corrente.Posta;

    // Si può spedire: indirizzo, server e password sono salvati.
    public bool Configurata => _impostazioni.Corrente.Posta.Completa;

    // Salva le impostazioni. Con nuovaPassword vuota resta la password già salvata (se non c'è, è un errore).
    public void SalvaConfigurazione(PostaImpostazioni configurazione, string? nuovaPassword)
    {
        var pulita = configurazione.Normalizzata();
        pulita.PasswordProtetta = string.IsNullOrEmpty(nuovaPassword)
            ? _impostazioni.Corrente.Posta.PasswordProtetta
            : ProtezioneSegreti.Proteggi(nuovaPassword);

        if (pulita.Errore() is { } errore) throw new InvalidOperationException(errore);
        if (!pulita.HasPassword) throw new InvalidOperationException("Inserisci la password della posta.");

        _impostazioni.Modifica(i => i.Posta = pulita);
    }

    // Toglie tutto, password compresa.
    public void RimuoviConfigurazione() => _impostazioni.Modifica(i => i.Posta = new PostaImpostazioni());

    // Spedisce con le impostazioni salvate.
    public Task InviaAsync(MessaggioPosta messaggio, CancellationToken ct = default)
    {
        var configurazione = _impostazioni.Corrente.Posta;
        if (!configurazione.Completa)
            throw new InvalidOperationException("La posta non è ancora configurata: inserisci i dati in Impostazioni, sezione «Posta elettronica».");

        return InviaAsync(messaggio, configurazione, password: null, ct);
    }

    // Mail di prova al mittente stesso, con i dati del modulo (anche non ancora salvati). Senza password nuova usa quella salvata.
    public Task InviaProvaAsync(PostaImpostazioni configurazione, string? password, CancellationToken ct = default)
    {
        var pulita = configurazione.Normalizzata();
        if (pulita.Errore() is { } errore) throw new InvalidOperationException(errore);

        var messaggio = new MessaggioPosta
        {
            Oggetto = "Prova di EdilManager",
            Testo = "Questa è una mail di prova inviata da EdilManager.\n\nSe la stai leggendo, l'invio della posta dall'app funziona.",
        };
        messaggio.Destinatari.Add(pulita.IndirizzoMittente!);

        // La password salvata è quella di _impostazioni: serve solo se il modulo non ne porta una nuova.
        pulita.PasswordProtetta = _impostazioni.Corrente.Posta.PasswordProtetta;
        return InviaAsync(messaggio, pulita, password, ct);
    }

    private async Task InviaAsync(MessaggioPosta messaggio, PostaImpostazioni configurazione, string? password, CancellationToken ct)
    {
        // Garantisce che indirizzo, server e porta ci siano e siano validi, qualunque sia il chiamante.
        if (configurazione.Errore() is { } problema) throw new InvalidOperationException(problema);

        password = string.IsNullOrEmpty(password)
            ? configurazione.HasPassword
                ? ProtezioneSegreti.Rivela(configurazione.PasswordProtetta!)
                : throw new InvalidOperationException("Inserisci la password della posta.")
            : password;

        var mime = Costruisci(messaggio, configurazione);

        using var client = _creaClient();
        client.Timeout = TimeoutMillisecondi;
        try
        {
            await client.ConnectAsync(configurazione.Server!, configurazione.Porta, Opzioni(configurazione.Sicurezza), ct);
            await client.AuthenticateAsync(configurazione.UtenteEffettivo!, password, ct);
            await client.SendAsync(mime, ct);
            await client.DisconnectAsync(true, ct);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or InvalidOperationException))
        {
            throw Traduci(ex, configurazione);
        }
    }

    private static SecureSocketOptions Opzioni(SicurezzaPosta sicurezza) =>
        sicurezza == SicurezzaPosta.StartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect;

    private static MimeMessage Costruisci(MessaggioPosta messaggio, PostaImpostazioni configurazione)
    {
        if (messaggio.Destinatari.Count == 0) throw new InvalidOperationException("Manca il destinatario.");

        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(configurazione.NomeMittente ?? string.Empty, configurazione.IndirizzoMittente!));
        foreach (var destinatario in messaggio.Destinatari)
        {
            var indirizzo = destinatario?.Trim();
            if (indirizzo is null || !Contatti.EmailValida(indirizzo))
                throw new InvalidOperationException($"L'indirizzo del destinatario non è valido: «{destinatario}».");
            mime.To.Add(new MailboxAddress(string.Empty, indirizzo));
        }

        mime.Subject = messaggio.Oggetto;
        var corpo = new BodyBuilder { TextBody = messaggio.Testo };
        foreach (var allegato in messaggio.Allegati)
            corpo.Attachments.Add(allegato.NomeFile, allegato.Contenuto, ContentType.Parse(MimeTypes.GetMimeType(allegato.NomeFile)));
        mime.Body = corpo.ToMessageBody();
        return mime;
    }

    private static InvalidOperationException Traduci(Exception ex, PostaImpostazioni c)
    {
        var server = $"{c.Server}:{c.Porta}";
        return ex switch
        {
            SslHandshakeException => new InvalidOperationException(
                $"Non riesco a stabilire un collegamento sicuro con {server}. Controlla il tipo di sicurezza e la porta: " +
                "di solito SSL/TLS con la 465, oppure STARTTLS con la 587.", ex),
            AuthenticationException => new InvalidOperationException(
                "Il server non accetta utente o password. Controlla di averli scritti giusti; se la posta usa l'autenticazione a due fattori " +
                "serve una «password per app» al posto di quella normale.", ex),
            SmtpCommandException { ErrorCode: SmtpErrorCode.SenderNotAccepted } s => new InvalidOperationException(
                $"Il server non accetta il mittente {s.Mailbox?.Address ?? c.IndirizzoMittente}: l'indirizzo deve essere quello dell'account di posta.", ex),
            SmtpCommandException { ErrorCode: SmtpErrorCode.RecipientNotAccepted } r => new InvalidOperationException(
                $"Il server non accetta il destinatario {r.Mailbox?.Address}. Controlla che l'indirizzo sia scritto giusto.", ex),
            SmtpCommandException s => new InvalidOperationException($"Il server ha rifiutato il messaggio: {s.Message}", ex),
            SmtpProtocolException => new InvalidOperationException(
                $"Il server {server} ha risposto in modo inatteso. Controlla il tipo di sicurezza e la porta. ({ex.Message})", ex),
            TimeoutException => new InvalidOperationException($"Il server {server} non risponde (tempo scaduto).", ex),
            SocketException or IOException => new InvalidOperationException(
                $"Non riesco a collegarmi a {server}. Controlla la connessione a Internet, il nome del server e la porta. ({ex.Message})", ex),
            _ => new InvalidOperationException($"Invio non riuscito: {ex.Message}", ex),
        };
    }
}
