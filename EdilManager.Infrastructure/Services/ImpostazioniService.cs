using System.Text.Json;

namespace EdilManager.Infrastructure.Services;

public class Impostazioni
{
    // Se attivo, ogni fattura importata viene copiata in CartellaArchivio.
    public bool ArchivioAttivo { get; set; }
    public string? CartellaArchivio { get; set; }

    // Cartella da cui "Importa cartella" legge le fatture con un clic (se manca o non esiste più, la si sceglie al momento).
    public string? CartellaImportazione { get; set; }

    // Cartella in cui si aprono i salvataggi dei fogli presenze.
    public string? CartellaEsportazione { get; set; }

    // L'utente ha scelto "Più tardi" nel modulo dei dati azienda mostrato al primo avvio: non lo si ripropone a ogni avvio.
    public bool AziendaSaltata { get; set; }

    // Giorni dalla data fattura dopo i quali una fattura da pagare risulta scaduta quando il documento non indica la scadenza
    // (0 = senza scadenza indicata non è mai scaduta).
    public int GiorniScadenzaPredefiniti { get; set; } = 30;

    // Invio della posta dall'app (server SMTP, mittente, password cifrata).
    public PostaImpostazioni Posta { get; set; } = new();
}

// Impostazioni dell'utente in un file JSON nella cartella dati: sopravvive agli aggiornamenti e si estende aggiungendo proprietà.
public class ImpostazioniService
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _file;
    private readonly object _gate = new();
    private Impostazioni _corrente;
    // Il file c'è ma non si è riusciti a leggerlo (usato da un altro programma): quello che si ha in memoria sono solo i valori
    // predefiniti e salvarli sopra al file perderebbe tutte le impostazioni (compresa la password della posta cifrata).
    private bool _letturaFallita;

    public ImpostazioniService(string file)
    {
        _file = file;
        (_corrente, _letturaFallita) = Carica(file, TentativiLettura);
    }

    private const int TentativiLettura = 5;
    private const int AttesaTraTentativiMs = 100;

    // Copia: chi legge non può modificare lo stato interno senza passare da Modifica.
    public Impostazioni Corrente
    {
        get
        {
            // Duplica copia tutto, comprese le sezioni annidate (Posta): una nuova proprietà non si dimentica.
            lock (_gate)
            {
                if (_letturaFallita) RiprovaLettura(tentativi: 1);   // il file potrebbe essersi liberato nel frattempo
                return Duplica(_corrente);
            }
        }
    }

    public void Modifica(Action<Impostazioni> modifica)
    {
        lock (_gate)
        {
            if (_letturaFallita)
            {
                RiprovaLettura(TentativiLettura);
                if (_letturaFallita)
                    throw new IOException("Il file delle impostazioni non si può leggere in questo momento (forse è usato da un altro programma): " +
                                          "le impostazioni non vengono toccate. Riprova tra poco.");
            }

            // Si lavora su una copia: se la scrittura del file fallisce (disco pieno, permessi) lo stato in memoria
            // resta quello salvato, e non diverge dal file fino alla chiusura dell'app.
            var copia = Duplica(_corrente);
            modifica(copia);
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            // Scrittura atomica: un crollo a metà non lascia un file a metà.
            var temporaneo = _file + ".tmp";
            File.WriteAllText(temporaneo, JsonSerializer.Serialize(copia, Json));
            File.Move(temporaneo, _file, overwrite: true);
            _corrente = copia;
        }
    }

    private static Impostazioni Duplica(Impostazioni i) => JsonSerializer.Deserialize<Impostazioni>(JsonSerializer.Serialize(i))!;

    private void RiprovaLettura(int tentativi)
    {
        var (valori, fallita) = Carica(_file, tentativi);
        if (fallita) return;
        _corrente = valori;
        _letturaFallita = false;
    }

    // Legge il file. Mancante: valori predefiniti. Bloccato (anche dopo qualche tentativo): valori predefiniti ma LetturaFallita,
    // così il file non viene sovrascritto. Con contenuto non valido: se ne conserva una copia (.bad-data) e si riparte dai predefiniti.
    private static (Impostazioni Valori, bool LetturaFallita) Carica(string file, int tentativi)
    {
        if (!File.Exists(file)) return (new Impostazioni(), false);

        string testo;
        try
        {
            testo = LeggiConRiprova(file, tentativi);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (new Impostazioni(), true);
        }

        try
        {
            var caricate = JsonSerializer.Deserialize<Impostazioni>(testo) ?? new Impostazioni();
            caricate.Posta ??= new PostaImpostazioni(); // un file scritto a mano con "Posta": null
            return (caricate, false);
        }
        catch (JsonException)
        {
            // Il primo salvataggio sostituirà il file: l'originale (con la password della posta cifrata) non va perso.
            try
            {
                File.Copy(file, $"{file}.bad-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Copia di sicurezza non riuscita: si procede comunque, il file non era comunque leggibile.
            }
            return (new Impostazioni(), false);
        }
    }

    private static string LeggiConRiprova(string file, int tentativi)
    {
        for (var tentativo = 1; ; tentativo++)
        {
            try
            {
                return File.ReadAllText(file);
            }
            catch (Exception ex) when (tentativo < tentativi && (ex is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(AttesaTraTentativiMs);   // un antivirus o la sincronizzazione del disco possono tenerlo un attimo
            }
        }
    }
}
