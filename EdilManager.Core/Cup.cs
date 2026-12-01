using System.Text.RegularExpressions;

namespace EdilManager.Core;

public static class Cup
{
    // 15 caratteri: lettera, 2 cifre, lettera, 11 cifre (come nel parser delle fatture).
    private static readonly Regex Formato = new(@"^[A-Z]\d{2}[A-Z]\d{11}$", RegexOptions.CultureInvariant);

    // Un CUP dentro un testo qualsiasi (con o senza l'etichetta «CUP»): dopo le 11 cifre non ne devono seguire altre,
    // ma può seguire una lettera, perché i PDF a volte lo stampano attaccato alla parola dopo ("CUP:H93E24000620008Tipo").
    private static readonly Regex Ricerca =
        new(@"(?<![A-Za-z0-9])[A-Z]\d{2}[A-Z]\d{11}(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string Normalizza(string? cup) => (cup ?? string.Empty).Trim().ToUpperInvariant();

    // I CUP diversi presenti nel testo (maiuscoli, senza ripetizioni, nell'ordine in cui compaiono).
    public static IReadOnlyList<string> Trova(string? testo) =>
        string.IsNullOrEmpty(testo)
            ? []
            : Ricerca.Matches(testo).Select(m => m.Value.ToUpperInvariant()).Distinct().ToList();

    // Una fattura che riguarda più cantieri non si può attribuire a uno solo: il chiamante la scarta.
    public static string MessaggioPiuCup(IReadOnlyCollection<string> cup) =>
        $"La fattura contiene più CUP diversi ({string.Join(", ", cup)}): non si può assegnare a un solo cantiere, quindi è stata scartata.";

    public static bool Valido(string? cup) => Formato.IsMatch(Normalizza(cup));
}
