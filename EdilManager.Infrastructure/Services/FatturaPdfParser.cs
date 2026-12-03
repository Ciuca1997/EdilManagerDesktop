using EdilManager.Core;
using System.Globalization;
using System.Text.RegularExpressions;
using EdilManager.Core.Entities;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace EdilManager.Infrastructure.Services;

// Due percorsi: il PDF di visualizzazione standard di una fattura elettronica (blocchi Cedente/Cessionario, riepilogo IVA),
// letto con regole precise; qualsiasi altro PDF, letto con regole generiche e meno affidabili.
// Le righe di dettaglio non vengono estratte.
public static class FatturaPdfParser
{
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Data = @"(\d{1,2}[/.\-]\d{1,2}[/.\-]\d{2,4})";
    private const string Importo = @"(?:€|eur(?:o)?)?\s*(-?\d{1,3}(?:\.\d{3})*,\d{2}|-?\d+,\d{2})";

    private static readonly Regex PivaEtichettata =
        new(@"(?:p\.?\s*iva|partita\s*iva|vat(?:\s*(?:number|no\.?|id))?)\s*[:\-]?\s*(?:IT)?\s*(\d{11})\b", Opt);
    private static readonly Regex PivaConPrefisso = new(@"\bIT\s?(\d{11})\b", Opt);
    private static readonly Regex CodiceFiscale =
        new(@"(?:c\.?\s*f\.?|cod(?:ice)?\.?\s*fisc(?:ale)?\.?)\s*[:\-]?\s*([A-Z]{6}\d{2}[A-Z]\d{2}[A-Z]\d{3}[A-Z]|\d{11})\b", Opt);
    private static readonly Regex Numero =
        new(@"(?:fattura|invoice|documento|doc\.|nota\s+(?:di\s+)?credito)\s*(?:di\s+vendita\s*)?(?:num(?:ero)?\.?|nr\.?|n°|nº|n\.?)\s*[:\-]?\s*([A-Z0-9][A-Z0-9/\-\.]*)(?:\s+del\s+" + Data + ")?", Opt);
    private static readonly Regex NumeroEtichetta =
        new(@"\bnumero(?:\s+(?:fattura|documento))?\s*[:\-]?\s*([A-Z0-9][A-Z0-9/\-\.]*)", Opt);
    private static readonly Regex DataDocumento =
        new(@"\bdata(?:\s+(?:fattura|documento|emissione))?\s*[:\-]?\s*" + Data, Opt);
    private static readonly Regex QualsiasiData = new(Data, Opt);
    private static readonly Regex Scadenza =
        new(@"scadenza(?:\s+(?:pagamento|fattura))?\s*[:\-]?\s*" + Data, Opt);
    private static readonly Regex ModalitaPagamento = new(@"\b(MP\d{2})\b");
    private static readonly Regex FormaGiuridica =
        new(@"\b(s\.?\s?r\.?\s?l\.?s?|s\.?\s?p\.?\s?a\.?|s\.?\s?n\.?\s?c\.?|s\.?\s?a\.?\s?s\.?|s\.?\s?c\.?\s?a?\s?r?\.?\s?l?\.?|ditta|impresa|di\s+[A-Z][a-z]+\s+[A-Z][a-z]+)\b", Opt);

    // "TD01 fattura 266 30-12-2023 SUBM70N": tipo, descrizione, numero, data, codice destinatario.
    // Si cerca nel testo appiattito perché la descrizione del tipo (es. TD24) può andare a capo.
    private static readonly Regex IntestazioneDocumento =
        new(@"\b(TD\d{2})\b.*?(\S+)\s+(\d{1,2}[/.\-]\d{1,2}[/.\-]\d{2,4})\s+\S+", Opt);
    // Cifre limitate (fino a 15 intere e 5 gruppi di migliaia): importi più lunghi non sono reali e farebbero andare in overflow il decimal.
    private static readonly Regex TokenImporto = new(@"^-?(?:\d{1,3}(?:\.\d{3}){0,5}|\d{1,15}),\d{2}$");
    // Il PDF a volte spezza un importo su due righe: "12.000,0" e "0".
    private static readonly Regex ImportoSpezzato = new(@"(\d,\d)\s+(\d)(?=\s|$)");
    private static readonly decimal[] AliquoteIva = [0m, 4m, 5m, 10m, 22m];
    // I codici natura (N1, N2.1...) sono sempre maiuscoli: "n1" minuscolo è testo della descrizione ("pz.288, n1").
    private static readonly Regex AliquotaRiga = new(@"^(?:\d{1,2},\d{2}|N\d(?:\.\d)?)$", RegexOptions.CultureInvariant);
    // Seconda metà, andata a capo, di una riga di metadati: "Rif. testo: 3CMAA032831Rif. data: 25-09-2024Rif. numero: 112,00".
    private static readonly Regex MetadatiContinuazione = new(@"^Rif\.\s+(?:testo|data|numero):", Opt);
    // Il totale di una riga è quantità × prezzo: a volte il PDF lo stampa con più di due decimali.
    private static readonly Regex TotaleRiga = new(@"^-?(?:\d{1,3}(?:\.\d{3}){0,5}|\d{1,15}),\d{2,8}$");
    // Quantità e prezzo unitario possono avere più di due decimali.
    private static readonly Regex NumeroRiga = new(@"^-?(?:\d{1,3}(?:\.\d{3}){1,5}|\d{1,15}),\d{1,8}$");
    private static readonly Regex Sconto = new(@"^[+-]?\d+(?:[.,]\d+)?%$");

    private static readonly string[] EtichetteAnagrafica =
    [
        "Identificativo fiscale ai fini IVA", "Codice fiscale", "Denominazione", "Cognome nome", "Nome", "Cognome", "Titolo",
        "Regime fiscale", "Indirizzo", "Numero civico", "Comune", "Provincia", "Cap", "Nazione", "Telefono", "Fax",
        "Email", "Codice EORI",
    ];

    private static readonly string[] EtichetteTotale =
    [
        @"totale\s+(?:documento|fattura)", @"totale\s+(?:da|a)\s+pagare", @"importo\s+totale",
        @"totale\s+complessivo", @"netto\s+a\s+pagare", @"\btotale\b",
    ];
    private static readonly string[] EtichetteImponibile =
        [@"totale\s+imponibile", @"imponibile", @"totale\s+merce", @"totale\s+netto"];
    private static readonly string[] EtichetteImposta = [@"totale\s+iva", @"importo\s+iva", @"imposta", @"\biva\b"];

    // rigoroso: un PDF non standard è accettato solo se imponibile, imposta e totale sono tutti trovati e la somma torna
    // (serve quando si scansionano cartelle intere, dove ci sono anche contratti e preventivi).
    // ignoraCupNonValido: per «Importa comunque» dalla pagina Scarti: un CUP con refusi si ignora e la fattura entra senza cantiere.
    public static (Fornitore fornitore, Fattura fattura, string? cup) Parse(Stream pdf, bool rigoroso = false,
        bool ignoraCupNonValido = false)
    {
        var testo = EstraiTesto(pdf);
        if (string.IsNullOrWhiteSpace(testo))
            throw new InvalidOperationException("Il PDF non contiene testo leggibile (forse è una scansione).");

        var righe = testo.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var piatto = Regex.Replace(testo, @"\s+", " ");

        // Prima di tutto: una fattura con più CUP diversi si scarta, qualunque cosa dica il resto del documento.
        var cup = TrovaCup(piatto);

        var (fornitore, fattura, _) = IsVisualizzazioneStandard(piatto)
            ? ParseVisualizzazione(righe, piatto)
            : ParseGenerico(righe, piatto, rigoroso);

        // Il CUP scritto male si controlla solo dopo che la fattura si è letta bene: un contratto o un preventivo con un «CUP: …» sbagliato
        // si scarta per ciò che è (non è una fattura) e non compare come «importabile comunque».
        if (!ignoraCupNonValido && Cup.TrovaNonValidi(piatto) is { Count: > 0 } nonValidi)
            throw new CupNonValidoException(Cup.MessaggioNonValido(nonValidi));

        return (fornitore, fattura, cup);
    }

    private static bool IsVisualizzazioneStandard(string piatto) =>
        piatto.Contains("Cedente/prestatore", StringComparison.OrdinalIgnoreCase) &&
        piatto.Contains("RIEPILOGHI IVA", StringComparison.OrdinalIgnoreCase);

    private static (Fornitore, Fattura, string?) ParseVisualizzazione(string[] righe, string piatto)
    {
        var cedente = Blocco(piatto, "Cedente/prestatore", "Terzo Intermediario", "Rappresentante fiscale", "Cessionario/committente");

        var piva = Campo(cedente, "Identificativo fiscale ai fini IVA")?.Replace(" ", "");
        if (piva is not null && piva.StartsWith("IT", StringComparison.OrdinalIgnoreCase)) piva = piva[2..];
        var denominazione = Campo(cedente, "Denominazione")
                            ?? Campo(cedente, "Cognome nome")
                            ?? $"{Campo(cedente, "Nome")} {Campo(cedente, "Cognome")}".Trim();

        // Il cliente (cessionario/committente): serve per le fatture emesse dall'azienda, dove il cedente è l'azienda stessa.
        var cessionario = Blocco(piatto, "Cessionario/committente", "Tipologia documento", "Terzo Intermediario", "Rappresentante fiscale",
            "Cedente/prestatore");
        var cliente = Campo(cessionario, "Denominazione") ?? Campo(cessionario, "Cognome nome")
                      ?? $"{Campo(cessionario, "Nome")} {Campo(cessionario, "Cognome")}".Trim();
        if (cliente.Length is 0 or > 150) cliente = null;

        var intestazione = IntestazioneDocumento.Match(piatto);
        var numero = intestazione.Success ? intestazione.Groups[2].Value : null;
        var data = intestazione.Success ? ParseData(intestazione.Groups[3].Value) : null;
        var documento = TotaleDocumento(piatto);
        var totale = documento?.totale;
        var riepilogo = documento is null ? null : Riepilogo(piatto, documento.Value.totale, documento.Value.altri);

        VerificaDatiMancanti(
            (piva, "partita IVA del fornitore"), (denominazione, "denominazione del fornitore"),
            (numero, "numero"), (data, "data"), (riepilogo, "riepilogo IVA"), (totale, "totale"));

        var fornitore = new Fornitore
        {
            PartitaIva = piva!,
            CodiceFiscale = Campo(cedente, "Codice fiscale"),
            Denominazione = denominazione,
            Indirizzo = Campo(cedente, "Indirizzo"),
            Comune = Campo(cedente, "Comune"),
            Provincia = Campo(cedente, "Provincia"),
            Cap = Campo(cedente, "Cap"),
            Email = Campo(cedente, "Email"),
            Telefono = Campo(cedente, "Telefono"),
        };

        var fattura = new Fattura
        {
            NumeroDocumento = numero!,
            DataDocumento = data!.Value,
            TipoDocumento = intestazione!.Groups[1].Value.ToUpperInvariant(),
            Cliente = cliente,
            TotaleImponibile = riepilogo!.Value.imponibile,
            TotaleImposta = riepilogo.Value.imposta,
            TotaleDocumento = totale!.Value,
            ModalitaPagamento = ModalitaPagamento.Match(piatto) is { Success: true } mp ? mp.Groups[1].Value : null,
            DataScadenzaPagamento = TrovaScadenza(piatto),
            Righe = RigheSicure(righe, riepilogo.Value.imponibile),
        };

        return (fornitore, fattura, null);
    }

    // Le righe sono facoltative: un'anomalia nel loro testo non deve far rifiutare una fattura i cui totali sono già stati letti.
    private static List<RigaFattura> RigheSicure(string[] righe, decimal imponibile)
    {
        try { return Righe(righe, imponibile); }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException) { return []; }
    }

    private static (Fornitore, Fattura, string?) ParseGenerico(string[] righe, string piatto, bool rigoroso)
    {
        var piva = TrovaPartitaIva(piatto);
        var (numero, dataNumero) = TrovaNumero(piatto);
        var data = dataNumero ?? TrovaData(piatto);
        var totale = TrovaImporto(piatto, EtichetteTotale);
        var imponibile = TrovaImporto(piatto, EtichetteImponibile);
        var imposta = TrovaImporto(piatto, EtichetteImposta);

        VerificaDatiMancanti((piva, "partita IVA"), (numero, "numero"), (data, "data"), (totale, "totale"));
        if (rigoroso && (imponibile is null || imposta is null || Math.Abs(imponibile.Value + imposta.Value - totale!.Value) > 0.02m))
            throw new InvalidOperationException("Non sembra una fattura: imponibile, imposta e totale non sono coerenti.");

        // Se manca uno dei due tra imponibile e imposta, si ricava per differenza dal totale.
        var totaleDoc = totale!.Value;
        if (imponibile is null && imposta is not null) imponibile = totaleDoc - imposta;
        else if (imposta is null && imponibile is not null) imposta = totaleDoc - imponibile;
        var imponibileDoc = imponibile ?? totaleDoc;
        var impostaDoc = imposta ?? 0m;

        var fornitore = new Fornitore
        {
            PartitaIva = piva!,
            CodiceFiscale = CodiceFiscale.Match(piatto) is { Success: true } cf ? cf.Groups[1].Value.ToUpperInvariant() : null,
            Denominazione = TrovaDenominazione(righe, piva!) ?? $"Fornitore {piva}",
        };

        var fattura = new Fattura
        {
            NumeroDocumento = numero!,
            DataDocumento = data!.Value,
            TipoDocumento = Regex.IsMatch(piatto, @"nota\s+(?:di\s+)?credito", Opt) ? "TD04" : "TD01",
            TotaleImponibile = imponibileDoc,
            TotaleImposta = impostaDoc,
            TotaleDocumento = totaleDoc,
            DataScadenzaPagamento = TrovaScadenza(piatto),
        };

        return (fornitore, fattura, null);
    }

    private static void VerificaDatiMancanti(params (object? valore, string nome)[] campi)
    {
        var mancanti = campi.Where(c => c.valore is null || c.valore is string { Length: 0 }).Select(c => c.nome).ToList();
        if (mancanti.Count > 0)
            throw new InvalidOperationException(
                $"Non riesco a leggere questa fattura PDF, dati non trovati: {string.Join(", ", mancanti)}. " +
                "Se disponibile, importa la versione XML.");
    }

    private static string EstraiTesto(Stream pdf)
    {
        try
        {
            using var doc = PdfDocument.Open(pdf);
            return string.Join('\n', doc.GetPages().Select(p => ContentOrderTextExtractor.GetText(p)));
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException("Il file non è un PDF valido o è protetto da password.", ex);
        }
    }

    // --- Visualizzazione standard

    private static string Blocco(string piatto, string inizio, params string[] fine)
    {
        var i = piatto.IndexOf(inizio, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return string.Empty;
        var da = i + inizio.Length;
        var a = fine.Select(f => piatto.IndexOf(f, da, StringComparison.OrdinalIgnoreCase))
            .Where(x => x >= 0).DefaultIfEmpty(piatto.Length).Min();
        return piatto[da..a];
    }

    // Il testo è appiattito: il valore di un campo arriva fino alla successiva etichetta nota (anche se andava a capo).
    private static string? Campo(string blocco, string etichetta)
    {
        var altre = string.Join("|", EtichetteAnagrafica.Where(e => e != etichetta).Select(Regex.Escape));
        var m = Regex.Match(blocco, $@"(?<!\w){Regex.Escape(etichetta)}:\s*(.*?)(?=\s+(?:{altre}):|$)", Opt);
        return m.Success && m.Groups[1].Value.Trim() is { Length: > 0 } v ? v : null;
    }

    // Dopo "Importo bollo / Sconto / Arr. / Totale documento" seguono i valori (bollo, sconto, arrotondamento, totale):
    // il totale è l'ultimo della serie di importi consecutivi; dopo ci può essere altro (es. importo della ritenuta).
    // "altri" sono gli importi che lo precedono, utili per spiegare uno scarto con il riepilogo IVA.
    private static (decimal totale, decimal altri)? TotaleDocumento(string piatto)
    {
        var m = Regex.Match(piatto, @"Arr\.\s+Totale documento", Opt);
        var i = m.Success ? m.Index + m.Length : piatto.LastIndexOf("Totale documento", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        if (!m.Success) i += "Totale documento".Length;

        var importi = new List<decimal>();
        foreach (var token in piatto[i..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Equals("SI", StringComparison.OrdinalIgnoreCase)) continue; // bollo virtuale
            if (!TokenImporto.IsMatch(token)) break;
            importi.Add(LeggiImporto(token));
        }
        return importi.Count > 0 ? (importi[^1], importi[..^1].Sum(Math.Abs)) : null;
    }

    // Righe del riepilogo IVA: %IVA, [spese accessorie], imponibile, imposta; le righe esenti possono non avere l'aliquota
    // ("N1 25,01 0"). Gli importi del blocco si leggono in ordine e si cerca la sequenza di righe coerenti
    // (imposta = imponibile × aliquota) la cui somma dà il totale del documento.
    private static (decimal imponibile, decimal imposta)? Riepilogo(string piatto, decimal totale, decimal tolleranza)
    {
        var inizio = piatto.IndexOf("RIEPILOGHI IVA", StringComparison.OrdinalIgnoreCase);
        if (inizio < 0) return null;
        var blocco = piatto[inizio..];
        var fine = blocco.IndexOf("Importo bollo", StringComparison.OrdinalIgnoreCase);
        if (fine < 0) fine = blocco.LastIndexOf("Totale documento", StringComparison.OrdinalIgnoreCase);
        if (fine > 0) blocco = blocco[..fine];

        var importi = Importi(blocco);
        (decimal imponibile, decimal imposta)? migliore = null;
        var differenza = decimal.MaxValue;

        // Tetto ai passi: su un blocco anomalo (per esempio pieno di zeri) la ricerca ricorsiva crescerebbe in modo esponenziale.
        // Superato il tetto si usa la migliore soluzione trovata finora, che se non torna col totale fa rifiutare il file.
        var passi = 0;
        const int PassiMassimi = 200_000;

        void Cerca(int pos, decimal imponibile, decimal imposta, int righe)
        {
            if (++passi > PassiMassimi) return;
            if (righe > 0)
            {
                var d = Math.Abs(totale - imponibile - imposta);
                // A parità di scarto vince la soluzione con più righe (meno importi scartati).
                if (d < differenza || (d == differenza && migliore is not null &&
                                       imponibile + imposta > migliore.Value.imponibile + migliore.Value.imposta))
                {
                    differenza = d;
                    migliore = (imponibile, imposta);
                }
                if (d == 0m) return;
            }
            for (var p = pos; p < importi.Count; p++)
            {
                // %IVA, imponibile, imposta
                if (p + 2 < importi.Count && Coerente(importi[p], importi[p + 1], importi[p + 2]))
                    Cerca(p + 3, imponibile + importi[p + 1], imposta + importi[p + 2], righe + 1);
                if (differenza == 0m) return;
                // %IVA, spese accessorie, imponibile, imposta
                if (p + 3 < importi.Count && Coerente(importi[p], importi[p + 2], importi[p + 3]))
                    Cerca(p + 4, imponibile + importi[p + 2], imposta + importi[p + 3], righe + 1);
                if (differenza == 0m) return;
                // imponibile, imposta nulla (operazione esente o fuori campo, senza aliquota)
                if (p + 1 < importi.Count && importi[p] != 0m && importi[p + 1] == 0m)
                    Cerca(p + 2, imponibile + importi[p], imposta, righe + 1);
                if (differenza == 0m) return;
            }
        }
        Cerca(0, 0m, 0m, 0);

        // Il totale può includere bollo o arrotondamenti: si accetta solo lo scarto che essi spiegano.
        return migliore is not null && differenza <= tolleranza + 0.02m ? migliore : null;
    }

    private static bool Coerente(decimal aliquota, decimal imponibile, decimal imposta) =>
        AliquoteIva.Contains(aliquota) && Math.Abs(Math.Round(imponibile * aliquota / 100, 2) - imposta) <= 0.05m;

    // Righe di dettaglio: testo descrittivo (anche su più righe) che si chiude con "[qtà] [prezzo] [UM] [sconto%] aliquota totale".
    // L'unità di misura può andare a capo. Si tengono solo se la somma dei totali di riga torna con l'imponibile.
    private static List<RigaFattura> Righe(string[] righe, decimal imponibile)
    {
        var candidate = LeggiRighe(righe);
        // Il testo rimasto dopo l'ultima riga con prezzo sono note (cantiere, informazioni documento), non righe.
        return candidate.Count > 0 && Math.Abs(candidate.Sum(r => r.PrezzoTotale) - imponibile) <= ScartoMassimoRighe
            ? candidate
            : [];
    }

    // Quanto la somma delle righe può differire dall'imponibile del documento. Alcuni fornitori emettono fatture le cui righe sono
    // fuori di qualche decina di centesimi (arrotondamenti nel documento stesso, es. 2.800,10 contro 2.800,00): le righe sono giuste.
    // Una riga mancante o letta male scarta di più, quindi in quel caso le righe si scartano.
    private const decimal ScartoMassimoRighe = 1.00m;

    // Legge le righe dal testo senza controllare che la somma torni con l'imponibile (il controllo lo fa Righe).
    private static List<RigaFattura> LeggiRighe(string[] righe)
    {
        var inizio = Array.FindIndex(righe, r => r.StartsWith("Cod. articolo", StringComparison.OrdinalIgnoreCase));
        var fine = Array.FindIndex(righe, r => r.StartsWith("RIEPILOGHI IVA", StringComparison.OrdinalIgnoreCase));
        if (inizio < 0 || fine <= inizio) return [];

        var blocco = ImportoSpezzato.Replace(string.Join('\n', righe[inizio..fine]), "$1$2");
        var risultato = new List<RigaFattura>();
        var accumulo = new List<string>();
        var intestazione = false;
        // Il PDF a volte stampa il totale di una riga (con l'eventuale sconto davanti) prima della riga stessa: da solo su una riga,
        // a fondo pagina, oppure in coda a una riga di testo ("INE104 (Codifica 44,26", "180897 (Cod. -10.00% 62,54").
        // Si tiene da parte e va alla prima riga successiva che finisce con l'aliquota senza il totale.
        // coda/posizione: il pezzo di testo tolto dalla riga e dov'era, per rimetterlo se poi non serve.
        // esatto: il totale ha due decimali, come un importo vero; con 3-5 decimali ("lt 0,750", "186,825") è meno sicuro.
        (decimal totale, string? sconto, string coda, int posizione, bool esatto)? inSospeso = null;

        foreach (var riga in blocco.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // L'intestazione delle colonne si ripete a ogni pagina e si chiude con "Prezzo totale".
            if (riga.StartsWith("Cod. articolo", StringComparison.OrdinalIgnoreCase)) intestazione = true;
            if (intestazione)
            {
                if (riga.Contains("Prezzo totale", StringComparison.OrdinalIgnoreCase)) intestazione = false;
                continue;
            }

            // "Tipo dato: NUM. DOC.Rif. testo: ...Rif. numero: 118,00" (e la sua continuazione a capo "Rif. testo: ..."): metadati del
            // documento, mai un totale né la fine di una riga.
            if (riga.StartsWith("Tipo dato:", StringComparison.OrdinalIgnoreCase) || MetadatiContinuazione.IsMatch(riga))
            {
                accumulo.Add(riga);
                continue;
            }

            var token = riga.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string aliquota;
            decimal totale;
            string[] resto;
            // "1,00 3,30 22,00" con un totale da parte: 3,30 non è un'aliquota, quindi è il prezzo e 22,00 l'aliquota (riga senza totale).
            var fineRiga = FineRiga(token);
            var senzaTotale = fineRiga && inSospeso is not null && AliquotaReale(token[^1]) && !AliquotaReale(token[^2]);
            if (fineRiga && !senzaTotale)
            {
                // Il totale può avere più di due decimali (qtà × prezzo, es. 511,521): si arrotonda a due.
                (aliquota, totale, resto) = (token[^2], Math.Round(LeggiImporto(token[^1]), 2, MidpointRounding.AwayFromZero), token[..^2]);
                // Una riga completa chiude la ricerca: un totale rimasto da parte non era di una riga ma un numero nel testo.
                if (inSospeso is { coda.Length: > 0 } scartato)
                    accumulo.Insert(Math.Min(scartato.posizione, accumulo.Count), scartato.coda);
                inSospeso = null;
            }
            else if (inSospeso is { } sospeso && token.Length >= 2 && AliquotaRiga.IsMatch(token[^1]) && AliquotaReale(token[^1]))
            {
                (aliquota, totale, resto) = (token[^1], sospeso.totale, token[..^1]);
                // Lo sconto stampato col totale va dopo l'unità di misura, dove lo cerca CreaRiga.
                if (sospeso.sconto is not null && !(resto.Length > 0 && Sconto.IsMatch(resto[^1]))) resto = [.. resto, sospeso.sconto];
                inSospeso = null;
            }
            else if (TotaleInCoda(token) is { } coda)
            {
                // Un numero con 3-5 decimali non prende il posto di un totale con due decimali già messo da parte: resta testo.
                if (!coda.esatto && inSospeso is { esatto: true })
                {
                    accumulo.Add(riga);
                    continue;
                }
                // Se c'era già un totale da parte e ne arriva un altro, vale il più recente: il precedente torna testo.
                if (inSospeso is { coda.Length: > 0 } precedente)
                    accumulo.Insert(Math.Min(precedente.posizione, accumulo.Count), precedente.coda);
                if (coda.testo.Length > 0) accumulo.Add(coda.testo);
                // Un importo da solo su una riga non è mai testo (come prima): non si rimette. Quello in coda al testo sì.
                inSospeso = (coda.totale, coda.sconto, coda.testo.Length > 0 ? coda.coda : string.Empty, accumulo.Count, coda.esatto);
                continue;
            }
            else
            {
                accumulo.Add(riga);
                continue;
            }

            risultato.Add(CreaRiga(accumulo.SelectMany(a => a.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Concat(resto).ToList(),
                aliquota, totale));
            accumulo.Clear();
        }

        return risultato;
    }

    // La riga finisce con "aliquota totale". Con più di due decimali il totale è quantità × prezzo (511,521), ma un numero così può
    // anche essere un prezzo unitario preceduto dalla quantità ("3,00 1.976,82666"): per non scambiarli l'aliquota deve essere
    // una vera aliquota IVA (0, 4, 5, 10, 22) o un codice natura.
    private static bool FineRiga(string[] token)
    {
        if (token.Length < 2 || !AliquotaRiga.IsMatch(token[^2])) return false;
        if (TokenImporto.IsMatch(token[^1])) return true;
        return TotaleRiga.IsMatch(token[^1]) && AliquotaReale(token[^2]);
    }

    // Aliquota IVA vera (0, 4, 5, 10, 22) o codice natura (N1...): "1,00" o "3,00" sono quantità, non aliquote.
    // Sicura con qualsiasi parola: se non ha la forma di un'aliquota non è un'aliquota.
    private static bool AliquotaReale(string valore) =>
        AliquotaRiga.IsMatch(valore) && (valore[0] == 'N' || AliquoteIva.Contains(LeggiImporto(valore)));

    // Una riga che finisce con un importo (e davanti, a volte, uno sconto "-10.00%"): è il totale di una riga stampato in anticipo.
    // testo = ciò che resta della riga una volta tolti importo e sconto (può essere vuoto).
    private static (decimal totale, string? sconto, string testo, string coda, bool esatto)? TotaleInCoda(string[] token)
    {
        if (token.Length == 0 || !TotaleRiga.IsMatch(token[^1])) return null;

        var fine = token.Length - 1;
        string? sconto = null;
        if (fine > 0 && Sconto.IsMatch(token[fine - 1]))
        {
            sconto = token[fine - 1];
            fine--;
        }
        // Un numero con 3-8 decimali da solo su una riga ("0,750") è una quantità, non un totale: senza testo davanti serve un importo vero.
        var esatto = TokenImporto.IsMatch(token[^1]);
        if (!esatto && fine == 0) return null;

        var totale = Math.Round(LeggiImporto(token[^1]), 2, MidpointRounding.AwayFromZero);
        return (totale, sconto, string.Join(' ', token[..fine]), string.Join(' ', token[fine..]), esatto);
    }

    // Da destra: sconto%, poi l'ultima coppia "quantità prezzo" seguita al massimo da qualche parola (unità di misura);
    // se c'è un solo numero in fondo è il prezzo unitario. Tutto ciò che precede è descrizione.
    private static RigaFattura CreaRiga(List<string> parole, string aliquota, decimal totale)
    {
        decimal? sconto = null;
        if (parole.Count > 0 && Sconto.IsMatch(parole[^1]))
        {
            sconto = Math.Abs(decimal.Parse(parole[^1].TrimEnd('%').Replace(',', '.'), CultureInfo.InvariantCulture));
            parole.RemoveAt(parole.Count - 1);
        }

        decimal? quantita = null, prezzo = null;
        string? um = null;
        var k = -1;
        for (var i = parole.Count - 2; i >= 0 && i >= parole.Count - 5; i--)
        {
            if (!NumeroRiga.IsMatch(parole[i]) || !NumeroRiga.IsMatch(parole[i + 1])) continue;
            if (parole.Skip(i + 2).Any(p => NumeroRiga.IsMatch(p))) continue;
            k = i;
            break;
        }

        if (k >= 0)
        {
            quantita = LeggiNumero(parole[k]);
            prezzo = LeggiNumero(parole[k + 1]);
            um = parole.Count > k + 2 ? string.Join(' ', parole.Skip(k + 2)) : null;
            parole = parole[..k];
        }
        else if (parole.Count > 0 && NumeroRiga.IsMatch(parole[^1]))
        {
            prezzo = LeggiNumero(parole[^1]);
            parole = parole[..^1];
        }

        var descrizione = string.Join(' ', parole);
        // «Dati Cassa Previdenziale Imponibile %Contr. … TC04 1.100,00 4,00 44,00»: i due numeri sono imponibile e % del contributo
        // della cassa, non quantità e prezzo. La riga conta nei totali, ma quei campi non si riempiono.
        if (descrizione.StartsWith("Dati Cassa Previdenziale", StringComparison.OrdinalIgnoreCase))
            (quantita, prezzo, um) = (null, null, null);

        return new RigaFattura
        {
            Descrizione = descrizione,
            Quantita = quantita == 0 ? null : quantita,
            PrezzoUnitario = prezzo == 0 ? null : prezzo,
            UnitaMisura = um,
            Sconto = sconto == 0 ? null : sconto,
            AliquotaIVA = aliquota.StartsWith('N') ? 0m : LeggiImporto(aliquota),
            PrezzoTotale = totale,
        };
    }

    private static decimal LeggiNumero(string valore) =>
        decimal.Parse(valore.Replace(".", "").Replace(',', '.'), NumberStyles.Number | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture);

    private static List<decimal> Importi(string testo) =>
        ImportoSpezzato.Replace(testo, "$1$2")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => TokenImporto.IsMatch(t) || t == "0")
            .Select(t => t == "0" ? 0m : LeggiImporto(t)).ToList();

    private static decimal LeggiImporto(string valore) =>
        decimal.Parse(valore.Replace(".", "").Replace(',', '.'), NumberStyles.Number | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture);

    // --- Generico

    // Il primo numero valido nel documento è quasi sempre il fornitore (intestazione); il cliente compare dopo.
    private static string? TrovaPartitaIva(string testo)
    {
        foreach (var regex in new[] { PivaEtichettata, PivaConPrefisso })
            foreach (Match m in regex.Matches(testo))
                if (PartitaIvaValida(m.Groups[1].Value))
                    return m.Groups[1].Value;
        return null;
    }

    private static bool PartitaIvaValida(string piva) => DatiFiscali.PartitaIvaValida(piva);

    private static (string? numero, DateOnly? data) TrovaNumero(string testo)
    {
        foreach (Match m in Numero.Matches(testo))
            if (NumeroValido(m.Groups[1].Value) is { } n)
                return (n, m.Groups[2].Success ? ParseData(m.Groups[2].Value) : null);

        foreach (Match m in NumeroEtichetta.Matches(testo))
            if (NumeroValido(m.Groups[1].Value) is { } n)
                return (n, null);

        return (null, null);
    }

    // Scarta parole catturate per errore e le sole date.
    private static string? NumeroValido(string valore)
    {
        valore = valore.TrimEnd('.', '-', '/');
        return valore.Any(char.IsDigit) && !QualsiasiData.IsMatch(valore) ? valore : null;
    }

    // Solo date con etichetta: una data qualsiasi nel testo potrebbe essere quella di un DDT o di un ordine.
    private static DateOnly? TrovaData(string testo)
    {
        foreach (Match m in DataDocumento.Matches(testo))
            if (ParseData(m.Groups[1].Value) is { } d) return d;
        return null;
    }

    // Si prova ogni etichetta in ordine di specificità; l'ultima occorrenza è di solito il riepilogo a fine pagina.
    private static decimal? TrovaImporto(string testo, string[] etichette)
    {
        foreach (var etichetta in etichette)
        {
            var matches = Regex.Matches(testo, etichetta + @"\s*(?:documento|fattura|\(.*?\))?\s*[:\-]?\s*" + Importo, Opt);
            if (matches.Count == 0) continue;
            var valore = matches[^1].Groups[1].Value;
            if (decimal.TryParse(valore.Replace(".", "").Replace(',', '.'), NumberStyles.Number | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out var d))
                return d;
        }
        return null;
    }

    // L'intestazione del fornitore sta prima della sua partita IVA: si cerca la riga con una forma giuridica, altrimenti la prima riga.
    private static string? TrovaDenominazione(string[] righe, string piva)
    {
        var indice = Array.FindIndex(righe, r => r.Contains(piva, StringComparison.Ordinal));
        var candidate = righe
            .Take(Math.Max(indice, 1))
            .Where(r => r.Length is >= 3 and <= 80)
            .Where(r => !Regex.IsMatch(r, @"^(fattura|invoice|data|numero|pag|cliente|spett)", Opt))
            .ToList();

        return candidate.FirstOrDefault(r => FormaGiuridica.IsMatch(r))
               ?? candidate.FirstOrDefault(r => r.Any(char.IsLetter));
    }

    // --- Comuni

    private static DateOnly? TrovaScadenza(string testo) =>
        Scadenza.Match(testo) is { Success: true } s ? ParseData(s.Groups[1].Value) : null;

    // Il CUP può comparire in punti diversi (righe, note, intestazione), anche più volte: ripetuto è lo stesso CUP,
    // ma due CUP diversi vuol dire più cantieri e la fattura si scarta. Si cerca ogni codice nel formato giusto,
    // con o senza l'etichetta «CUP» (i codici dopo «CIG» non sono CUP). Un CUP con refusi (14 o 16 caratteri, lettere al posto
    // di cifre) fa scartare la fattura (lo controlla Parse, a lettura riuscita): l'utente può importarla comunque dalla pagina Scarti.
    private static string? TrovaCup(string testo)
    {
        var trovati = Cup.Trova(testo);
        if (trovati.Count > 1) throw new InvalidOperationException(Cup.MessaggioPiuCup(trovati));
        return trovati.Count == 1 ? trovati[0] : null;
    }

    private static DateOnly? ParseData(string valore)
    {
        var parti = valore.Split('/', '.', '-');
        if (parti.Length != 3 || !int.TryParse(parti[0], out var g) || !int.TryParse(parti[1], out var m) ||
            !int.TryParse(parti[2], out var a)) return null;
        if (a < 100) a += 2000;
        if (a is < 2000 or > 2100 || m is < 1 or > 12 || g < 1 || g > DateTime.DaysInMonth(a, m)) return null;
        return new DateOnly(a, m, g);
    }
}
