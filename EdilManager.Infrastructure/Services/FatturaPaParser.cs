using System.Xml.Linq;
using EdilManager.Core;
using EdilManager.Core.Entities;

namespace EdilManager.Infrastructure.Services;

public static class FatturaPaParser
{
    private static readonly XNamespace Ns = "http://ivaservizi.agenziaentrate.gov.it/docs/xsd/fatture/v1.2";

    public static (Fornitore fornitore, Fattura fattura, string? cup) Parse(Stream xmlStream, bool ignoraCupNonValido = false)
    {
        var doc = XDocument.Load(xmlStream);
        var root = doc.Root!;

        XElement? Desc(XElement? parent, string name)
        {
            if (parent == null) return null;
            foreach (var el in parent.Descendants())
                if (el.Name.LocalName == name) return el;
            return null;
        }

        var cedente = Desc(root, "CedentePrestatore")!;
        var datiAnag = Desc(cedente, "DatiAnagrafici")!;
        var anag = Desc(datiAnag, "Anagrafica")!;
        var sede = Desc(cedente, "Sede")!;

        var fornitore = new Fornitore
        {
            PartitaIva = Desc(datiAnag, "IdCodice")?.Value ?? string.Empty,
            CodiceFiscale = Desc(datiAnag, "CodiceFiscale")?.Value,
            Denominazione = Desc(anag, "Denominazione")?.Value
                            ?? $"{Desc(anag, "Nome")?.Value} {Desc(anag, "Cognome")?.Value}".Trim(),
            Indirizzo = Desc(sede, "Indirizzo")?.Value,
            Comune = Desc(sede, "Comune")?.Value,
            Provincia = Desc(sede, "Provincia")?.Value,
            Cap = Desc(sede, "CAP")?.Value,
            Email = Desc(cedente, "Email")?.Value,
            Telefono = Desc(cedente, "Telefono")?.Value,
        };

        // Il cliente: serve per le fatture emesse dall'azienda (cedente = azienda).
        var cessionario = Desc(root, "CessionarioCommittente");
        var anagCliente = Desc(cessionario, "Anagrafica");
        var cliente = Desc(anagCliente, "Denominazione")?.Value is { Length: > 0 } den
            ? den
            : $"{Desc(anagCliente, "Nome")?.Value} {Desc(anagCliente, "Cognome")?.Value}".Trim();

        var datiGenerali = Desc(root, "DatiGenerali")!;
        var datiGeneraliDoc = Desc(datiGenerali, "DatiGeneraliDocumento")!;

        var tipoDoc = Desc(datiGeneraliDoc, "TipoDocumento")?.Value ?? string.Empty;
        var numero = Desc(datiGeneraliDoc, "Numero")?.Value ?? string.Empty;
        var dataStr = Desc(datiGeneraliDoc, "Data")?.Value ?? string.Empty;
        DateOnly.TryParse(dataStr, out var dataDoc);

        var cup = CupUnico(root, ignoraCupNonValido);

        // Una fattura con più aliquote IVA ha un blocco DatiRiepilogo per aliquota: imponibile e imposta sono la somma di tutti.
        var riepiloghi = root.Descendants().Where(e => e.Name.LocalName == "DatiRiepilogo").ToList();
        var imponibile = riepiloghi.Sum(r => Importo(Desc(r, "ImponibileImporto")?.Value));
        var imposta = riepiloghi.Sum(r => Importo(Desc(r, "Imposta")?.Value));
        // Il totale scritto nel documento (comprende bollo e arrotondamenti, come nel PDF); se manca, imponibile + imposta.
        var totaleDichiarato = Importo(Desc(datiGeneraliDoc, "ImportoTotaleDocumento")?.Value);

        var datiPagamento = Desc(root, "DatiPagamento");
        var modalita = Desc(datiPagamento, "ModalitaPagamento")?.Value;
        var scadenzaStr = Desc(datiPagamento, "DataScadenzaPagamento")?.Value;
        DateOnly? scadenza = DateOnly.TryParse(scadenzaStr, out var s) ? s : null;
        decimal.TryParse(Desc(datiPagamento, "ImportoPagamento")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var importoPag);

        var righe = new List<RigaFattura>();
        var corpoDoc = root.Descendants().Where(e => e.Name.LocalName == "DettaglioLinee");
        foreach (var linea in corpoDoc)
        {
            decimal.TryParse(Desc(linea, "Quantita")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var qty);
            decimal.TryParse(Desc(linea, "PrezzoUnitario")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var prezzo);
            decimal.TryParse(Desc(linea, "AliquotaIVA")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var iva);
            decimal.TryParse(Desc(linea, "PrezzoTotale")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var totale);

            righe.Add(new RigaFattura
            {
                CodiceArticolo = Desc(linea, "CodiceValore")?.Value,
                Descrizione = Desc(linea, "Descrizione")?.Value ?? string.Empty,
                Quantita = qty == 0 ? null : qty,
                PrezzoUnitario = prezzo == 0 ? null : prezzo,
                UnitaMisura = Desc(linea, "UnitaMisura")?.Value,
                Sconto = ScontoRiga(linea),
                AliquotaIVA = iva,
                PrezzoTotale = totale,
            });
        }

        var fattura = new Fattura
        {
            NumeroDocumento = numero,
            DataDocumento = dataDoc,
            TipoDocumento = tipoDoc,
            Cliente = cliente.Length > 0 ? cliente : null,
            TotaleImponibile = imponibile,
            TotaleImposta = imposta,
            TotaleDocumento = totaleDichiarato > 0 ? totaleDichiarato : imponibile + imposta,
            ModalitaPagamento = modalita,
            DataScadenzaPagamento = scadenza,
            ImportoPagamento = importoPag == 0 ? null : importoPag,
            Righe = righe,
        };

        return (fornitore, fattura, cup);
    }

    // Lo sconto di una riga, in percentuale. In FatturaPA sta in DettaglioLinee/ScontoMaggiorazione (Tipo SC = sconto, MG = maggiorazione,
    // con Percentuale o Importo): le maggiorazioni non sono sconti e uno sconto dato solo in importo non ha una percentuale da mostrare.
    // Più sconti sulla stessa riga si applicano uno dopo l'altro (10% e 5% fanno 14,5%).
    private static decimal? ScontoRiga(XElement linea)
    {
        var residuo = 1m;
        var trovato = false;
        foreach (var sm in linea.Elements().Where(e => e.Name.LocalName == "ScontoMaggiorazione"))
        {
            var tipo = sm.Elements().FirstOrDefault(e => e.Name.LocalName == "Tipo")?.Value;
            var percentuale = Importo(sm.Elements().FirstOrDefault(e => e.Name.LocalName == "Percentuale")?.Value);
            if (!string.Equals(tipo?.Trim(), "SC", StringComparison.OrdinalIgnoreCase) || percentuale <= 0) continue;
            residuo *= 1 - percentuale / 100m;
            trovato = true;
        }
        return trovato ? Math.Round((1 - residuo) * 100m, 2) : null;
    }

    // Un importo del file (con il punto decimale); se manca o non si legge vale zero.
    private static decimal Importo(string? valore) =>
        decimal.TryParse(valore, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var importo)
            ? importo
            : 0m;

    // Il CUP può stare in più punti: DatiGenerali, DatiOrdineAcquisto, DatiContratto, DatiConvenzione..., ripetuto per riga,
    // oppure scritto nei testi liberi (Causale, Descrizione, RiferimentoTesto). Ripetuto è lo stesso CUP; due CUP diversi
    // vogliono dire più cantieri e la fattura si scarta (InvalidOperationException, che l'importazione riporta come scarto).
    // Un CUP dichiarato in `CodiceCUP` con refusi fa scartare la fattura (importabile comunque dagli Scarti), come nel PDF.
    private static string? CupUnico(XElement root, bool ignoraCupNonValido)
    {
        var validi = new List<string>();
        var nonValidi = new List<string>();

        foreach (var el in root.Descendants())
        {
            if (el.Name.LocalName == "CodiceCUP")
            {
                var cup = Cup.Normalizza(el.Value);
                // Segnaposto come «N/A», «ND» o «-» non sono né un CUP né un refuso: si ignorano (la fattura entra senza cantiere).
                var lista = Cup.Valido(cup) ? validi : Cup.SembraScrittoMale(cup) ? nonValidi : null;
                if (lista is not null && !lista.Contains(cup)) lista.Add(cup);
            }
            else if (!el.HasElements)
            {
                foreach (var cup in Cup.Trova(el.Value))
                    if (!validi.Contains(cup)) validi.Add(cup);
                foreach (var cup in Cup.TrovaNonValidi(el.Value))
                    if (!nonValidi.Contains(cup)) nonValidi.Add(cup);
            }
        }

        if (validi.Count > 1) throw new InvalidOperationException(Cup.MessaggioPiuCup(validi));
        if (!ignoraCupNonValido && nonValidi.Count > 0) throw new CupNonValidoException(Cup.MessaggioNonValido(nonValidi));
        return validi.Count == 1 ? validi[0] : null;
    }
}
