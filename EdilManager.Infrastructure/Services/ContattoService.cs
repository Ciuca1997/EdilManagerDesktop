using EdilManager.Core;
using EdilManager.Core.DTOs;
using EdilManager.Core.Entities;
using EdilManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EdilManager.Infrastructure.Services;

// La rubrica: i contatti inseriti a mano (commercialista, consulenti...) più i fornitori, con i recapiti letti dalle fatture.
public class ContattoService(IDbContextFactory<ApplicationDbContext> factory)
{
    // Tutte le voci in ordine alfabetico. I fornitori sono quelli con almeno una fattura ricevuta (come nell'elenco Fornitori).
    public async Task<List<RubricaVoceDto>> GetRubricaAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);

        var manuali = await db.Contatti.AsNoTracking()
            .Select(c => new RubricaVoceDto
            {
                Origine = OrigineContatto.Manuale, Id = c.Id, Nome = c.Nome, Dettaglio = c.Ruolo,
                Email = c.Email, Telefono = c.Telefono, Note = c.Note,
            })
            .ToListAsync(ct);

        var fornitori = await db.Fornitori.AsNoTracking()
            .Where(f => f.Fatture.Any(x => !x.Emessa))
            .Select(f => new RubricaVoceDto
            {
                Origine = OrigineContatto.Fornitore, Id = f.Id, Nome = f.Denominazione,
                Dettaglio = "P.IVA " + f.PartitaIva, Email = f.Email, Telefono = f.Telefono,
            })
            .ToListAsync(ct);

        return manuali.Concat(fornitori)
            .OrderBy(v => v.Nome, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<ContattoDto?> GetAsync(int id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Contatti.AsNoTracking().Where(c => c.Id == id)
            .Select(c => new ContattoDto { Nome = c.Nome, Ruolo = c.Ruolo, Email = c.Email, Telefono = c.Telefono, Note = c.Note })
            .FirstOrDefaultAsync(ct);
    }

    public async Task<int> CreaAsync(ContattoDto dto, CancellationToken ct = default)
    {
        var pulito = Normalizza(dto);
        Valida(pulito);

        await using var db = await factory.CreateDbContextAsync(ct);
        var contatto = new Contatto();
        Applica(contatto, pulito);
        db.Contatti.Add(contatto);
        await db.SaveChangesAsync(ct);
        return contatto.Id;
    }

    public async Task AggiornaAsync(int id, ContattoDto dto, CancellationToken ct = default)
    {
        var pulito = Normalizza(dto);
        Valida(pulito);

        await using var db = await factory.CreateDbContextAsync(ct);
        var contatto = await db.Contatti.FirstOrDefaultAsync(c => c.Id == id, ct)
                       ?? throw new InvalidOperationException("Il contatto non esiste più.");
        Applica(contatto, pulito);
        await db.SaveChangesAsync(ct);
    }

    public async Task EliminaAsync(int id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var contatto = await db.Contatti.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (contatto is null) return;
        db.Contatti.Remove(contatto);
        // Un contatto eliminato non deve restare come destinatario suggerito.
        db.UltimiDestinatari.RemoveRange(
            db.UltimiDestinatari.Where(u => u.Origine == OrigineContatto.Manuale && u.RiferimentoId == id));
        await db.SaveChangesAsync(ct);
    }

    // Le voci della rubrica a cui si può scrivere: con un indirizzo email valido. Prima i contatti inseriti a mano, poi i fornitori.
    public async Task<List<RubricaVoceDto>> GetDestinatariAsync(CancellationToken ct = default) =>
        (await GetRubricaAsync(ct))
        .Where(v => Contatti.EmailValida(v.Email))
        .OrderBy(v => v.Origine)
        .ThenBy(v => v.Nome, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    // L'ultimo destinatario usato per una funzione, se esiste ancora e ha un'email valida; altrimenti null (nessun suggerimento).
    public async Task<RubricaVoceDto?> GetUltimoDestinatarioAsync(string funzione, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var ultimo = await db.UltimiDestinatari.AsNoTracking().FirstOrDefaultAsync(u => u.Funzione == funzione, ct);
        if (ultimo is null) return null;

        return (await GetDestinatariAsync(ct)).FirstOrDefault(v => v.Origine == ultimo.Origine && v.Id == ultimo.RiferimentoId);
    }

    // Ricorda il destinatario scelto per una funzione (una sola riga per funzione: la volta dopo si riparte da qui).
    public async Task RicordaDestinatarioAsync(string funzione, OrigineContatto origine, int id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(funzione) || funzione.Length > 100)
            throw new ArgumentException("Il codice della funzione non è valido.", nameof(funzione));

        await using var db = await factory.CreateDbContextAsync(ct);
        var ultimo = await db.UltimiDestinatari.FirstOrDefaultAsync(u => u.Funzione == funzione, ct);
        if (ultimo is null)
        {
            ultimo = new UltimoDestinatario { Funzione = funzione };
            db.UltimiDestinatari.Add(ultimo);
        }

        ultimo.Origine = origine;
        ultimo.RiferimentoId = id;
        await db.SaveChangesAsync(ct);
    }

    // Email e telefono puliti e controllati: servono anche per la modifica dei recapiti di un fornitore.
    // Lancia InvalidOperationException con un messaggio leggibile se qualcosa non va.
    internal static (string? email, string? telefono) NormalizzaRecapiti(string? email, string? telefono)
    {
        var e = Testo(email);
        var t = Testo(telefono);
        if (e is not null && !Contatti.EmailValida(e))
            throw new InvalidOperationException("L'indirizzo email non sembra valido (esempio: nome@dominio.it).");
        if (e is { Length: > 200 }) throw new InvalidOperationException("L'email può contenere al massimo 200 caratteri.");
        if (t is { Length: > 30 }) throw new InvalidOperationException("Il telefono può contenere al massimo 30 caratteri.");
        return (e, t);
    }

    private static string? Testo(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static ContattoDto Normalizza(ContattoDto d) => new()
    {
        Nome = (d.Nome ?? string.Empty).Trim(),
        Ruolo = Testo(d.Ruolo),
        Email = Testo(d.Email),
        Telefono = Testo(d.Telefono),
        Note = Testo(d.Note),
    };

    private static void Valida(ContattoDto d)
    {
        if (d.Nome.Length == 0) throw new InvalidOperationException("Il nome è obbligatorio.");
        if (d.Nome.Length > 200) throw new InvalidOperationException("Il nome può contenere al massimo 200 caratteri.");
        if (d.Ruolo is { Length: > 100 }) throw new InvalidOperationException("Il ruolo può contenere al massimo 100 caratteri.");
        if (d.Note is { Length: > 1000 }) throw new InvalidOperationException("Le note possono contenere al massimo 1000 caratteri.");
        NormalizzaRecapiti(d.Email, d.Telefono);
    }

    private static void Applica(Contatto c, ContattoDto d)
    {
        c.Nome = d.Nome;
        c.Ruolo = d.Ruolo;
        c.Email = d.Email;
        c.Telefono = d.Telefono;
        c.Note = d.Note;
    }
}
