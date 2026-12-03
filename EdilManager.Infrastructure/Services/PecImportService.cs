using EdilManager.Core.DTOs;
using EdilManager.Core.Entities;
using EdilManager.Infrastructure.Persistence;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace EdilManager.Infrastructure.Services;

public class PecImportOptions
{
    public string Host { get; set; } = "imaps.pec.aruba.it";
    public int Port { get; set; } = 993;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

public class PecImportResult
{
    public int FattureImportate { get; set; }
    public int FattureDuplicate { get; set; }
    public List<string> Errori { get; set; } = new();
}

public class PecImportService
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<PecImportService> _logger;

    public PecImportService(ApplicationDbContext db, ILogger<PecImportService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<PecImportResult> ImportaFattureAsync(PecImportOptions options, CancellationToken ct = default)
    {
        var result = new PecImportResult();

        using var client = new ImapClient();
        await client.ConnectAsync(options.Host, options.Port, true, ct);
        await client.AuthenticateAsync(options.Username, options.Password, ct);

        var inbox = client.Inbox;
        await inbox.OpenAsync(FolderAccess.ReadOnly, ct);

        // Le fatture SDI arrivano da questo mittente ufficiale
        var query = SearchQuery.FromContains("@pec.fatturapa.it");
        var uids = await inbox.SearchAsync(query, ct);

        foreach (var uid in uids)
        {
            try
            {
                var message = await inbox.GetMessageAsync(uid, ct);
                await ProcessMessageAsync(message, result, ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Errore elaborazione email UID {Uid}", uid);
                result.Errori.Add($"UID {uid}: {ex.Message}");
            }
        }

        await client.DisconnectAsync(true, ct);
        return result;
    }

    private async Task ProcessMessageAsync(MimeMessage message, PecImportResult result, CancellationToken ct)
    {
        foreach (var attachment in message.Attachments)
        {
            if (attachment is not MimePart part) continue;

            var fileName = part.FileName ?? string.Empty;
            if (!fileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) continue;

            using var stream = new MemoryStream();
            await part.Content!.DecodeToAsync(stream, ct);
            stream.Position = 0;

            try
            {
                var (fornitore, fattura, cup) = FatturaPaParser.Parse(stream);
                var esito = await SalvaFatturaAsync(fornitore, fattura, cup, ct);
                if (esito.Nuova) result.FattureImportate++;
                else result.FattureDuplicate++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Errore parsing allegato {File}", fileName);
                result.Errori.Add($"{fileName}: {ex.Message}");
            }
        }
    }

    public async Task<EsitoSalvataggio> SalvaFatturaAsync(Fornitore fornitore, Fattura fattura, string? cup,
        CancellationToken ct = default, bool aggiornaAnagrafica = true)
    {
        // Upsert fornitore per P.IVA
        var fornitoreSalvato = await _db.Fornitori
            .FirstOrDefaultAsync(f => f.PartitaIva == fornitore.PartitaIva, ct);

        if (fornitoreSalvato == null)
        {
            _db.Fornitori.Add(fornitore);
            fornitoreSalvato = fornitore;
        }
        else if (aggiornaAnagrafica)
        {
            fornitoreSalvato.Denominazione = fornitore.Denominazione;
            fornitoreSalvato.Indirizzo = fornitore.Indirizzo;
            fornitoreSalvato.Comune = fornitore.Comune;
            fornitoreSalvato.Provincia = fornitore.Provincia;
            fornitoreSalvato.Cap = fornitore.Cap;
        }

        // Email e telefono: quelli scritti a mano dall'utente non si toccano; gli altri li aggiorna l'XML (se il file li ha)
        // e li completa il PDF solo se mancavano. Un valore assente nel file non cancella mai quello già salvato.
        if (!fornitoreSalvato.ContattoModificato && !ReferenceEquals(fornitoreSalvato, fornitore))
        {
            fornitoreSalvato.Email = Scegli(fornitoreSalvato.Email, fornitore.Email, aggiornaAnagrafica);
            fornitoreSalvato.Telefono = Scegli(fornitoreSalvato.Telefono, fornitore.Telefono, aggiornaAnagrafica);
        }

        await _db.SaveChangesAsync(ct);
        fattura.FornitoreId = fornitoreSalvato.Id;

        // Fattura EMESSA dall'azienda: il cedente ha la P.IVA dell'azienda (se i dati azienda sono compilati).
        var emessa = await EmessaAsync(fornitore.PartitaIva, ct);

        // Evita duplicati (stesso fornitore + numero + data). Una fattura già presente resta com'è, anche nel cantiere
        // (può essere stato cambiato a mano): per l'archivio valgono i dati salvati, non quelli del file.
        // Unica eccezione: la classificazione «emessa» e il cliente, che si completano se prima mancavano.
        var esistente = await _db.Fatture
            .Include(f => f.Cantiere)
            .FirstOrDefaultAsync(f => f.FornitoreId == fattura.FornitoreId &&
                                      f.NumeroDocumento == fattura.NumeroDocumento &&
                                      f.DataDocumento == fattura.DataDocumento, ct);
        if (esistente is not null)
        {
            var modificata = false;
            if (emessa && !esistente.Emessa) (esistente.Emessa, modificata) = (true, true);
            if (esistente.Emessa && esistente.Cliente is null && fattura.Cliente is not null)
                (esistente.Cliente, modificata) = (fattura.Cliente, true);
            if (modificata) await _db.SaveChangesAsync(ct);

            return new EsitoSalvataggio(false, fornitoreSalvato.Denominazione, esistente.Cantiere?.Nome,
                fattura.NumeroDocumento, fattura.DataDocumento, esistente.CantiereId, false, esistente.TotaleDocumento, null,
                esistente.Emessa, esistente.Cliente);
        }

        // Il cliente si tiene solo per le emesse (nelle altre il cliente è l'azienda stessa).
        fattura.Emessa = emessa;
        if (!emessa) fattura.Cliente = null;

        // Associa cantiere per CUP se presente. Vale anche per le emesse (sono ricavi di quel cantiere): restano però fuori dai suoi
        // totali, che sono costi, e dalla sua cartella in archivio.
        string? nomeCantiere = null;
        int? cantiereId = null;
        var cantiereCreato = false;
        if (!string.IsNullOrWhiteSpace(cup))
        {
            var cantiere = await _db.Cantieri.FirstOrDefaultAsync(c => c.CUP == cup, ct);
            if (cantiere == null)
            {
                cantiere = new Cantiere { CUP = cup, Nome = cup };
                _db.Cantieri.Add(cantiere);
                await _db.SaveChangesAsync(ct);
                cantiereCreato = true;
            }
            fattura.CantiereId = cantiere.Id;
            nomeCantiere = cantiere.Nome;
            cantiereId = cantiere.Id;
        }

        _db.Fatture.Add(fattura);
        await _db.SaveChangesAsync(ct);

        // Nomi dal database (non dal file): il fornitore può essere stato rinominato.
        return new EsitoSalvataggio(true, fornitoreSalvato.Denominazione, nomeCantiere,
            fattura.NumeroDocumento, fattura.DataDocumento, cantiereId, cantiereCreato, fattura.TotaleDocumento,
            fattura.Righe.Select(r => r.Descrizione).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d)),
            emessa, fattura.Cliente);
    }

    private static string? Scegli(string? attuale, string? dalFile, bool sovrascrivi)
    {
        var nuovo = string.IsNullOrWhiteSpace(dalFile) ? null : dalFile.Trim();
        if (nuovo is null) return attuale;
        return sovrascrivi || string.IsNullOrWhiteSpace(attuale) ? nuovo : attuale;
    }

    // True se la P.IVA è quella dell'azienda (dati azienda compilati): le fatture di questo cedente sono emesse da noi.
    private async Task<bool> EmessaAsync(string pivaCedente, CancellationToken ct)
    {
        var azienda = await _db.Aziende.Select(a => a.PartitaIva).FirstOrDefaultAsync(ct);
        return PartiteIvaUguali(azienda, pivaCedente);
    }

    // Confronta solo le cifre (senza prefisso IT, spazi o trattini); servono 11 cifre da entrambe le parti.
    internal static bool PartiteIvaUguali(string? a, string? b)
    {
        var ca = SoloCifre(a);
        return ca.Length == 11 && ca == SoloCifre(b);
    }

    private static string SoloCifre(string? valore) => new((valore ?? string.Empty).Where(char.IsDigit).ToArray());
}
