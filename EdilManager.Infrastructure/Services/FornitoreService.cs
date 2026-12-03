using EdilManager.Core;
using EdilManager.Core.DTOs;
using EdilManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EdilManager.Infrastructure.Services;

public class FornitoreService(IDbContextFactory<ApplicationDbContext> factory)
{
    public async Task<List<FornitoreListDto>> GetAllAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        // Le fatture emesse dall'azienda non fanno di lei un fornitore: chi ha solo fatture emesse non compare.
        return await db.Fornitori
            .Where(f => f.Fatture.Any(x => !x.Emessa))
            .OrderBy(f => f.Denominazione)
            .Select(f => new FornitoreListDto
            {
                Id = f.Id,
                PartitaIva = f.PartitaIva,
                Denominazione = f.Denominazione,
                Comune = f.Comune,
                Provincia = f.Provincia,
                FattureCount = f.Fatture.Count(x => !x.Emessa),
            })
            .ToListAsync(ct);
    }

    public async Task<FornitoreDetailDto?> GetByIdAsync(int id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var fornitore = await db.Fornitori
            .Where(f => f.Id == id)
            .Select(f => new FornitoreDetailDto
            {
                Id = f.Id,
                PartitaIva = f.PartitaIva,
                CodiceFiscale = f.CodiceFiscale,
                Denominazione = f.Denominazione,
                Indirizzo = f.Indirizzo,
                Comune = f.Comune,
                Provincia = f.Provincia,
                Cap = f.Cap,
                Email = f.Email,
                Telefono = f.Telefono,
            })
            .FirstOrDefaultAsync(ct);
        if (fornitore is null) return null;

        var fatture = await db.Fatture
            .Where(f => f.FornitoreId == id && !f.Emessa)
            .OrderByDescending(f => f.DataDocumento).ThenByDescending(f => f.Id)
            .Select(FatturaProjections.ToListDto)
            .ToListAsync(ct);

        // SQLite non sa fare Sum su decimal: si somma in memoria.
        fornitore.Fatture = fatture;
        fornitore.TotaleFatture = fatture.Sum(f => Documenti.ConSegno(f.TipoDocumento, f.TotaleDocumento));
        return fornitore;
    }

    // Email e telefono sono l'unica parte modificabile di un fornitore (il resto viene dalle fatture). Ciò che si scrive qui
    // resta: le importazioni successive non lo sovrascrivono più (ContattoModificato).
    public async Task AggiornaContattiAsync(int id, string? email, string? telefono, CancellationToken ct = default)
    {
        var (emailPulita, telefonoPulito) = ContattoService.NormalizzaRecapiti(email, telefono);

        await using var db = await factory.CreateDbContextAsync(ct);
        var fornitore = await db.Fornitori.FirstOrDefaultAsync(f => f.Id == id, ct)
                        ?? throw new InvalidOperationException("Il fornitore non esiste più.");
        fornitore.Email = emailPulita;
        fornitore.Telefono = telefonoPulito;
        fornitore.ContattoModificato = true;
        await db.SaveChangesAsync(ct);
    }
}
