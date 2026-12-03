using System.Text.Json.Serialization;
using EdilManager.Core;

namespace EdilManager.Infrastructure.Services;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SicurezzaPosta
{
    // Collegamento cifrato fin dall'inizio (di solito porta 465).
    Ssl = 0,
    // Collegamento che passa alla cifratura con STARTTLS (di solito porta 587).
    StartTls = 1,
}

// Come si spedisce la posta (SMTP). Sta in settings.json; la password è cifrata con la protezione di Windows (DPAPI),
// quindi vale solo per questo utente su questo computer e non si legge dal file.
public class PostaImpostazioni
{
    public const string ServerPredefinito = "smtp.libero.it";
    public const int PortaPredefinita = 465;

    public string? Server { get; set; } = ServerPredefinito;
    public int Porta { get; set; } = PortaPredefinita;
    public SicurezzaPosta Sicurezza { get; set; } = SicurezzaPosta.Ssl;

    // Se vuoto si usa l'indirizzo del mittente (è così per Libero e per quasi tutti gli altri).
    public string? Utente { get; set; }
    public string? IndirizzoMittente { get; set; }
    // Nome che il destinatario vede accanto all'indirizzo (facoltativo).
    public string? NomeMittente { get; set; }

    // Password cifrata con DPAPI, in base64. Mai la password in chiaro.
    public string? PasswordProtetta { get; set; }

    [JsonIgnore]
    public bool HasPassword => !string.IsNullOrEmpty(PasswordProtetta);

    [JsonIgnore]
    public string? UtenteEffettivo => string.IsNullOrWhiteSpace(Utente) ? IndirizzoMittente : Utente;

    // Tutto ciò che serve per spedire c'è (e la password è salvata).
    [JsonIgnore]
    public bool Completa => Errore() is null && HasPassword;

    // Copia ripulita: niente spazi ai bordi, campi vuoti a null.
    public PostaImpostazioni Normalizzata()
    {
        static string? Testo(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        return new PostaImpostazioni
        {
            Server = Testo(Server),
            Porta = Porta,
            Sicurezza = Sicurezza,
            Utente = Testo(Utente),
            IndirizzoMittente = Testo(IndirizzoMittente),
            NomeMittente = Testo(NomeMittente),
            PasswordProtetta = PasswordProtetta,
        };
    }

    // Il primo problema trovato (con un messaggio leggibile) o null se i dati vanno bene. La password si controlla a parte.
    public string? Errore()
    {
        if (!Contatti.EmailValida(IndirizzoMittente))
            return "L'indirizzo email del mittente non è valido (esempio: nome@libero.it).";
        if (IndirizzoMittente!.Length > 200) return "L'indirizzo email può contenere al massimo 200 caratteri.";
        if (string.IsNullOrWhiteSpace(Server) || Server.Any(char.IsWhiteSpace))
            return $"Il server della posta in uscita è obbligatorio e non può contenere spazi (per Libero: {ServerPredefinito}).";
        if (Server.Length > 200) return "Il nome del server può contenere al massimo 200 caratteri.";
        if (Porta is < 1 or > 65535) return "La porta deve essere un numero da 1 a 65535.";
        if (Utente is { Length: > 200 }) return "L'utente può contenere al massimo 200 caratteri.";
        if (NomeMittente is { Length: > 100 }) return "Il nome del mittente può contenere al massimo 100 caratteri.";
        return null;
    }
}
