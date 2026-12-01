using System.Text.RegularExpressions;

namespace EdilManager.Core;

// Fattura con un CUP scritto male (14 o 16 caratteri, lettere al posto di cifre...): di solito è un refuso del fornitore.
// L'importazione la scarta, ma l'utente può importarla comunque dalla pagina Scarti (senza cantiere).
public class CupNonValidoException(string message) : InvalidOperationException(message);

public static class Cup
{
    // 15 caratteri: lettera, 2 cifre, lettera, 11 cifre (come nel parser delle fatture).
    private static readonly Regex Formato = new(@"^[A-Z]\d{2}[A-Z]\d{11}$", RegexOptions.CultureInvariant);

    // Un CUP dentro un testo qualsiasi (con o senza l'etichetta «CUP»): dopo le 11 cifre non ne devono seguire altre,
    // ma può seguire una lettera, perché i PDF a volte lo stampano attaccato alla parola dopo ("CUP:H93E24000620008Tipo").
    private static readonly Regex Ricerca =
        new(@"(?<![A-Za-z0-9])[A-Z]\d{2}[A-Z]\d{11}(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Un codice scritto dopo l'etichetta «CUP» (anche «CUP n.», «CUP cantiere», «CUP=») che sembra un CUP ma non ha il formato giusto.
    private static readonly Regex Etichettato =
        new(@"\bCUP\b(?:\s+(?:cantiere|n\.?|nr\.?|n°))*\s*[:=\-.]?\s*([A-Za-z0-9]{8,20})(?![A-Za-z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Un codice con l'etichetta «CIG» (codice dei bandi) non è un CUP, anche se scritto con lo stesso formato.
    private static readonly Regex EtichettaCig =
        new(@"\bCIG(?:\s+(?:n\.?|nr\.?|n°))?\s*[:=\-.]?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string Normalizza(string? cup) => (cup ?? string.Empty).Trim().ToUpperInvariant();

    public static bool Valido(string? cup) => Formato.IsMatch(Normalizza(cup));

    // Un valore che ha l'aria di un CUP scritto male (refuso del fornitore): comincia con una lettera, ha almeno 8 caratteri tra lettere e
    // cifre e almeno una cifra, ma non ha il formato giusto. «N/A», «ND», «-», «0000» o un numero di sole cifre non lo sono.
    public static bool SembraScrittoMale(string? valore)
    {
        var v = Normalizza(valore);
        return v.Length >= 8 && v.All(char.IsLetterOrDigit) && char.IsLetter(v[0]) && v.Any(char.IsDigit) && !Formato.IsMatch(v);
    }

    // I CUP diversi presenti nel testo (maiuscoli, senza ripetizioni, nell'ordine in cui compaiono). I codici dopo «CIG» si ignorano.
    public static IReadOnlyList<string> Trova(string? testo)
    {
        if (string.IsNullOrEmpty(testo)) return [];

        var trovati = new List<string>();
        foreach (Match m in Ricerca.Matches(testo))
        {
            var prima = testo.Substring(Math.Max(0, m.Index - 16), Math.Min(16, m.Index));
            if (EtichettaCig.IsMatch(prima)) continue;
            var cup = m.Value.ToUpperInvariant();
            if (!trovati.Contains(cup)) trovati.Add(cup);
        }
        return trovati;
    }

    // Codici scritti dopo l'etichetta «CUP» che non hanno il formato di un CUP (refusi del fornitore). Servono almeno 8 caratteri
    // e una cifra, così «CUP cantiere Servigliano» o «CUP: n. 5» non contano.
    public static IReadOnlyList<string> TrovaNonValidi(string? testo)
    {
        if (string.IsNullOrEmpty(testo)) return [];

        // I CUP validi si tolgono prima: quello attaccato alla parola dopo ("CUP:H93E24000620008Tipo") non è un refuso, e il numero
        // che segue un CUP valido andato a capo ("CUP:" / "H93E..." / "00413395") non va preso per un CUP: al suo posto resta un segnaposto.
        var resto = Ricerca.Replace(testo, "§");
        var trovati = new List<string>();
        foreach (Match m in Etichettato.Matches(resto))
        {
            var codice = m.Groups[1].Value.ToUpperInvariant();
            // Un CUP comincia con una lettera: un numero di sole cifre dopo «CUP» è altro (codice cliente, ordine...).
            if (SembraScrittoMale(codice) && !trovati.Contains(codice)) trovati.Add(codice);
        }
        return trovati;
    }

    // Una fattura che riguarda più cantieri non si può attribuire a uno solo: il chiamante la scarta.
    public static string MessaggioPiuCup(IReadOnlyCollection<string> cup) =>
        $"La fattura contiene più CUP diversi ({string.Join(", ", cup)}): non si può assegnare a un solo cantiere, quindi è stata scartata.";

    public static string MessaggioNonValido(IReadOnlyCollection<string> cup) =>
        $"La fattura contiene un CUP scritto male ({string.Join(", ", cup.Select(c => $"{c}, {c.Length} caratteri"))}): un CUP ha questa forma, " +
        "15 caratteri in tutto: lettera, 2 cifre, lettera, 11 cifre. Se è un refuso del fornitore puoi importarla comunque dalla pagina Scarti, senza cantiere.";
}
