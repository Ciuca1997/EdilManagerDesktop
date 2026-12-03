using System.Xml;
using EdilManager.Core;
using EdilManager.Core.DTOs;
using EdilManager.Core.Entities;
using EdilManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace EdilManager.Infrastructure.Services;

public class FatturaService(IDbContextFactory<ApplicationDbContext> factory, ArchivioFatture archivio, ScartiService scarti)
{
    // Le fatture RICEVUTE (costi). Quelle emesse dall'azienda hanno una pagina a parte: GetEmesseAsync.
    public async Task<List<FatturaListDto>> GetAllAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Fatture
            .Where(f => !f.Emessa)
            .OrderByDescending(f => f.DataDocumento).ThenByDescending(f => f.Id)
            .Select(FatturaProjections.ToListDto)
            .ToListAsync(ct);
    }

    // Le fatture emesse dall'azienda (il cedente ha la P.IVA dell'azienda), con il cliente.
    public async Task<List<FatturaListDto>> GetEmesseAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Fatture
            .Where(f => f.Emessa)
            .OrderByDescending(f => f.DataDocumento).ThenByDescending(f => f.Id)
            .Select(FatturaProjections.ToListDto)
            .ToListAsync(ct);
    }

    public async Task<int> ContaEmesseAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Fatture.CountAsync(f => f.Emessa, ct);
    }

    // Allinea le fatture già nel database ai dati dell'azienda: emessa = il cedente ha la P.IVA dell'azienda. Serve all'avvio e quando
    // i dati azienda cambiano (la P.IVA si può inserire dopo aver importato). Senza una P.IVA valida non cambia niente.
    // Restituisce quante fatture sono cambiate. Il cliente delle emesse già importate si completa reimportando il file.
    public async Task<int> RiclassificaEmesseAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var azienda = await db.Aziende.Select(a => a.PartitaIva).FirstOrDefaultAsync(ct);
        if (!PecImportService.PartiteIvaUguali(azienda, azienda)) return 0; // P.IVA assente o non di 11 cifre

        var fatture = await db.Fatture.Include(f => f.Fornitore).ToListAsync(ct);
        var cambiate = 0;
        foreach (var f in fatture)
        {
            var emessa = PecImportService.PartiteIvaUguali(azienda, f.Fornitore.PartitaIva);
            if (f.Emessa == emessa) continue;
            f.Emessa = emessa;
            if (!emessa) f.Cliente = null;
            cambiate++;
        }
        if (cambiate > 0) await db.SaveChangesAsync(ct);
        return cambiate;
    }

    // Il fornitore è senza elenco fatture (Fatture resta vuoto).
    public async Task<FatturaDetailDto?> GetByIdAsync(int id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Fatture
            .Where(f => f.Id == id)
            .Select(f => new FatturaDetailDto
            {
                Id = f.Id,
                NumeroDocumento = f.NumeroDocumento,
                DataDocumento = f.DataDocumento,
                TipoDocumento = f.TipoDocumento,
                TotaleImponibile = f.TotaleImponibile,
                TotaleImposta = f.TotaleImposta,
                TotaleDocumento = f.TotaleDocumento,
                ModalitaPagamento = f.ModalitaPagamento,
                DataScadenzaPagamento = f.DataScadenzaPagamento,
                Stato = f.Stato,
                DataPagamento = f.DataPagamento,
                ImportoPagamento = f.ImportoPagamento,
                Emessa = f.Emessa,
                Cliente = f.Cliente,
                Fornitore = new FornitoreDetailDto
                {
                    Id = f.Fornitore.Id,
                    PartitaIva = f.Fornitore.PartitaIva,
                    CodiceFiscale = f.Fornitore.CodiceFiscale,
                    Denominazione = f.Fornitore.Denominazione,
                    Indirizzo = f.Fornitore.Indirizzo,
                    Comune = f.Fornitore.Comune,
                    Provincia = f.Fornitore.Provincia,
                    Cap = f.Fornitore.Cap,
                    Email = f.Fornitore.Email,
                },
                Cantiere = f.Cantiere == null
                    ? null
                    : new CantiereListDto { Id = f.Cantiere.Id, CUP = f.Cantiere.CUP, Nome = f.Cantiere.Nome, Interno = f.Cantiere.Interno },
                Righe = f.Righe.OrderBy(r => r.Id).Select(r => new RigaFatturaDto
                {
                    Id = r.Id,
                    CodiceArticolo = r.CodiceArticolo,
                    Descrizione = r.Descrizione,
                    Quantita = r.Quantita,
                    PrezzoUnitario = r.PrezzoUnitario,
                    UnitaMisura = r.UnitaMisura,
                    Sconto = r.Sconto,
                    AliquotaIVA = r.AliquotaIVA,
                    PrezzoTotale = r.PrezzoTotale,
                }).ToList(),
            })
            .FirstOrDefaultAsync(ct);
    }

    // Cambia lo stato di pagamento di più fatture in una volta. Pagata richiede la data del pagamento; negli altri stati
    // la data viene tolta. Restituisce quante fatture sono state aggiornate (quelle cancellate nel frattempo si saltano).
    public async Task<int> ImpostaStatoAsync(IReadOnlyCollection<int> ids, StatoPagamento stato, DateOnly? dataPagamento,
        CancellationToken ct = default)
    {
        if (stato == StatoPagamento.Pagata && dataPagamento is null)
            throw new InvalidOperationException("Indica la data del pagamento.");
        if (stato == StatoPagamento.Pagata && dataPagamento > DateOnly.FromDateTime(DateTime.Today))
            throw new InvalidOperationException("La data del pagamento non può essere nel futuro.");

        await using var db = await factory.CreateDbContextAsync(ct);
        var fatture = await db.Fatture.Where(f => ids.Contains(f.Id)).ToListAsync(ct);
        foreach (var f in fatture)
        {
            f.Stato = stato;
            f.DataPagamento = stato == StatoPagamento.Pagata ? dataPagamento : null;
        }
        await db.SaveChangesAsync(ct);
        return fatture.Count;
    }

    public record EsitoAssegnazione(int Aggiornate, string? Avviso);

    // Assegna (o toglie, con null) il cantiere a più fatture. Se l'archivio è attivo, i file delle fatture già archiviati
    // vengono copiati anche nella cartella del nuovo cantiere. L'avviso dice se qualche copia non è riuscita.
    public async Task<EsitoAssegnazione> ImpostaCantiereAsync(IReadOnlyCollection<int> ids, int? cantiereId,
        CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        string? nomeCantiere = null;
        if (cantiereId is { } cid)
            nomeCantiere = await db.Cantieri.Where(c => c.Id == cid).Select(c => c.Nome).FirstOrDefaultAsync(ct)
                           ?? throw new InvalidOperationException("Cantiere non trovato.");

        var fatture = await db.Fatture.Include(f => f.Fornitore).Where(f => ids.Contains(f.Id)).ToListAsync(ct);
        foreach (var f in fatture) f.CantiereId = cantiereId;
        await db.SaveChangesAsync(ct);

        string? avviso = null;
        if (nomeCantiere is not null)
        {
            // Cartelle e copie di file (magari su una cartella di rete) per ogni fattura: fuori dal thread dell'interfaccia,
            // altrimenti con centinaia di fatture la finestra resta ferma finché non finiscono.
            var avvisi = await Task.Run(() =>
            {
                var elenco = new List<string>();
                foreach (var f in fatture)
                {
                    ct.ThrowIfCancellationRequested();
                    var esito = new EsitoSalvataggio(false, f.Fornitore.Denominazione, nomeCantiere, f.NumeroDocumento, f.DataDocumento);
                    if (archivio.CopiaInCantiere(esito, nomeCantiere) is { } a) elenco.Add(a);
                }
                return elenco;
            }, ct);
            if (avvisi.Count > 0)
                avviso = $"Le fatture sono state assegnate, ma {avvisi.Count} copie nell'archivio non sono riuscite. {avvisi[0]}";
        }
        return new EsitoAssegnazione(fatture.Count, avviso);
    }

    // Sceglie il parser in base all'estensione del file.
    // Nuova = false se la fattura (stesso fornitore, numero e data) era già presente.
    // ignoraCupNonValido: solo per «Importa comunque» dagli Scarti (un CUP scritto male si ignora, la fattura entra senza cantiere).
    public async Task<EsitoSalvataggio> ImportaAsync(Stream contenuto, string nomeFile, CancellationToken ct = default,
        bool pdfRigoroso = false, bool ignoraCupNonValido = false)
    {
        var estensione = Path.GetExtension(nomeFile).ToLowerInvariant();
        var isPdf = estensione == ".pdf";
        var (fornitore, fattura, cup) = estensione switch
        {
            ".xml" => ParseXml(contenuto, ignoraCupNonValido),
            ".pdf" => FatturaPdfParser.Parse(contenuto, pdfRigoroso, ignoraCupNonValido),
            _ => throw new InvalidOperationException($"Formato «{estensione}» non supportato (solo XML e PDF)."),
        };

        await using var db = await factory.CreateDbContextAsync(ct);
        var import = new PecImportService(db, NullLogger<PecImportService>.Instance);
        return await import.SalvaFatturaAsync(fornitore, fattura, cup, ct, aggiornaAnagrafica: !isPdf);
    }

    // Cerca fatture XML e PDF nella cartella e in tutte le sottocartelle e importa quelle valide; il resto viene scartato
    // con il motivo. I PDF non standard si accettano solo se gli importi sono coerenti (contratti e preventivi non passano).
    public Task<ImportCartellaResult> ImportaCartellaAsync(string cartella,
        IProgress<ImportCartellaProgress>? progress = null, CancellationToken ct = default)
    {
        if (!Directory.Exists(cartella))
            throw new DirectoryNotFoundException($"La cartella «{cartella}» non esiste.");

        var opzioni = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var file = Directory.EnumerateFiles(cartella, "*", opzioni)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".xml" or ".pdf");
        return ImportaElencoAsync(file, cartella, pdfRigoroso: true, progress, ct);
    }

    // Importa i file scelti dall'utente: qui un PDF non standard viene letto con le regole generiche anche se meno certo.
    public Task<ImportCartellaResult> ImportaFileAsync(IEnumerable<string> file,
        IProgress<ImportCartellaProgress>? progress = null, CancellationToken ct = default) =>
        ImportaElencoAsync(file, null, pdfRigoroso: false, progress, ct);

    // Gli XML vanno prima dei PDF: se esistono entrambi per la stessa fattura vince l'XML, più completo
    // (il PDF verrebbe poi riconosciuto come duplicato).
    // L'annullamento si controlla tra un file e l'altro: ogni file è importato per intero oppure per niente,
    // e il risultato parziale viene restituito (Annullata = true) invece di lanciare un'eccezione.
    private async Task<ImportCartellaResult> ImportaElencoAsync(IEnumerable<string> elenco, string? radice,
        bool pdfRigoroso, IProgress<ImportCartellaProgress>? progress, CancellationToken ct)
    {
        // L'elenco dei file è "pigro": la scansione delle cartelle (anche di rete) parte qui, quindi va fuori dal thread
        // dell'interfaccia, altrimenti la finestra di avanzamento e il suo pulsante «Annulla» resterebbero bloccati.
        var file = await Task.Run(() => elenco
            .OrderBy(f => Path.GetExtension(f).Equals(".xml", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList(), CancellationToken.None);

        var risultato = new ImportCartellaResult { Totale = file.Count };
        progress?.Report(new ImportCartellaProgress(0, file.Count, string.Empty));

        foreach (var percorso in file)
        {
            if (ct.IsCancellationRequested)
            {
                risultato.Annullata = true;
                break;
            }

            var nome = radice is null ? Path.GetFileName(percorso) : Path.GetRelativePath(radice, percorso);
            progress?.Report(new ImportCartellaProgress(risultato.Elaborati, file.Count, nome));

            EsitoImport esito;
            string? motivo = null;
            var importabile = false;
            var emessa = false;
            Exception? eccezione = null;
            RisultatoArchivio? copia = null;
            NuovoCantiere? nuovoCantiere = null;
            try
            {
                if (new FileInfo(percorso).Length > DimensioneMassima)
                {
                    esito = EsitoImport.Scartata;
                    motivo = "File troppo grande per essere una fattura.";
                }
                else
                {
                    // La lettura del PDF è pesante: fuori dal thread dell'interfaccia.
                    (esito, copia, nuovoCantiere) = await Task.Run(async () =>
                    {
                        async Task<EsitoSalvataggio> Importa(bool ignoraCupNonValido)
                        {
                            await using var stream = File.OpenRead(percorso);
                            return await ImportaAsync(stream, percorso, CancellationToken.None, pdfRigoroso, ignoraCupNonValido);
                        }

                        EsitoSalvataggio salvata;
                        try
                        {
                            salvata = await Importa(false);
                        }
                        // Il CUP scritto male di questo stesso file è già stato accettato dagli Scarti («Importa comunque»).
                        catch (CupNonValidoException) when (scarti.CupNonValidoAccettato(percorso))
                        {
                            salvata = await Importa(true);
                        }
                        emessa = salvata.Emessa;
                        // Anche per le fatture già presenti: si copia ciò che manca nell'archivio. Una copia fallita
                        // non invalida l'import (la fattura è già nel database).
                        var nuovo = salvata is { CantiereCreato: true, CantiereId: { } cid, Cantiere: { } cup }
                            ? new NuovoCantiere(cid, cup, salvata.Fornitore, salvata.Numero, salvata.Data, salvata.Totale, salvata.Descrizione)
                            : null;
                        return (salvata.Nuova ? EsitoImport.Importata : EsitoImport.Duplicata, archivio.Copia(percorso, salvata), nuovo);
                    }, CancellationToken.None);
                }
            }
            catch (CupNonValidoException ex)
            {
                // Scartata, ma l'utente può importarla comunque dalla pagina Scarti (senza cantiere).
                (esito, motivo, importabile) = (EsitoImport.Scartata, ex.Message, true);
            }
            catch (InvalidOperationException ex)
            {
                (esito, motivo) = (EsitoImport.Scartata, ex.Message);
            }
            catch (Exception ex)
            {
                (esito, motivo, eccezione) = (EsitoImport.Errore, ex.Message, ex);
            }

            // Ogni file scartato (o non leggibile) finisce nella cartella degli scarti, con il motivo; un file che invece
            // si importa (o è già presente) smette di essere uno scarto. Lettura e copia dei file fuori dal thread dell'interfaccia.
            var motivoScarto = esito == EsitoImport.Errore ? $"Errore durante la lettura: {motivo}" : motivo;
            var avvisoScarti = await Task.Run(() =>
            {
                if (esito is EsitoImport.Scartata or EsitoImport.Errore)
                    return scarti.Registra(percorso, motivoScarto!, errore: esito == EsitoImport.Errore, importabile);
                scarti.RimuoviSeImportato(percorso);
                return null;
            }, CancellationToken.None);
            if (avvisoScarti is not null) risultato.AvvisiScarti.Add(new FileScartato(nome, avvisoScarti));

            switch (esito)
            {
                case EsitoImport.Importata:
                    risultato.Importate++;
                    if (emessa) risultato.Emesse++;
                    break;
                case EsitoImport.Duplicata: risultato.Duplicate++; break;
                case EsitoImport.Scartata: risultato.Scartati.Add(new FileScartato(nome, motivo!)); break;
                default: risultato.Errori.Add(new FileScartato(nome, motivo!)); break;
            }
            risultato.Elaborati++;
            if (nuovoCantiere is not null) risultato.NuoviCantieri.Add(nuovoCantiere);
            if (copia is not null)
            {
                risultato.Copiate += copia.Copiate.Count;
                if (copia.Avviso is not null) risultato.AvvisiArchivio.Add(new FileScartato(nome, copia.Avviso));
            }
            progress?.Report(new ImportCartellaProgress(risultato.Elaborati, file.Count, nome, esito, motivo, eccezione,
                copia?.Copiate, copia?.Avviso));
        }

        return risultato;
    }

    // Il file è stato importato dalla pagina Scarti: Nuova = false se la fattura era già nel database.
    public record EsitoImportScarto(bool Nuova, string Fornitore, string Numero, DateOnly Data, string? Avviso);

    // «Importa comunque» (oggi solo per un CUP scritto male): importa la copia che sta negli scarti ignorando il CUP, quindi la fattura
    // entra senza cantiere (si assegna poi da Fatture). Se riesce il file esce dagli scarti e finisce nell'archivio fatture, se attivo.
    // Un file che anche così non si legge fa lanciare InvalidOperationException con il motivo.
    public async Task<EsitoImportScarto> ImportaScartoAsync(string nomeFile, CancellationToken ct = default)
    {
        var scarto = await Task.Run(() => scarti.Elenco().FirstOrDefault(s => s.NomeFile == nomeFile), ct)
                     ?? throw new InvalidOperationException("Il file non è più negli scarti.");
        if (!scarto.Importabile)
            throw new InvalidOperationException("Questo file non si può importare comunque: il motivo dello scarto non si può ignorare.");

        EsitoSalvataggio salvata;
        await using (var stream = File.OpenRead(scarto.Percorso))
            // Non rigoroso: il file era già stato letto bene (il CUP si controlla a lettura riuscita), anche se l'importazione da cui viene
            // era «Importa fatture», che per i PDF non standard non è rigorosa. Rigoroso potrebbe rifiutare ciò che era passato.
            salvata = await ImportaAsync(stream, scarto.Percorso, ct, pdfRigoroso: false, ignoraCupNonValido: true);

        var avvisi = new List<string>();
        if (archivio.Copia(scarto.Percorso, salvata).Avviso is { } avvisoArchivio) avvisi.Add(avvisoArchivio);
        try
        {
            // La scelta si ricorda: rilanciando «Importa cartella» lo stesso file non torna negli scarti.
            scarti.AccettaCupNonValido(scarto.Percorso);
            scarti.Elimina(nomeFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            avvisi.Add($"La fattura è stata importata, ma non sono riuscito a toglierla dagli scarti: {ex.Message}");
        }

        return new EsitoImportScarto(salvata.Nuova, salvata.Fornitore, salvata.Numero, salvata.Data,
            avvisi.Count == 0 ? null : string.Join(" ", avvisi));
    }

    private const long DimensioneMassima = 30 * 1024 * 1024;

    private static (Fornitore, Fattura, string?) ParseXml(Stream xml, bool ignoraCupNonValido)
    {
        const string nonValida = "Il file non è una fattura elettronica FatturaPA valida.";
        try
        {
            var parsed = FatturaPaParser.Parse(xml, ignoraCupNonValido);

            // Il parser tollera i campi mancanti: senza questi dati non è una fattura utilizzabile.
            if (string.IsNullOrWhiteSpace(parsed.fornitore.PartitaIva) ||
                string.IsNullOrWhiteSpace(parsed.fattura.NumeroDocumento) ||
                parsed.fattura.DataDocumento == default)
                throw new InvalidOperationException(nonValida);

            return parsed;
        }
        catch (Exception ex) when (ex is NullReferenceException or XmlException)
        {
            throw new InvalidOperationException(nonValida, ex);
        }
    }
}
