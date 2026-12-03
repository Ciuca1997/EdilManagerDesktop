namespace EdilManager.Core;

public static class Contatti
{
    // Un indirizzo email plausibile: una sola chiocciola, qualcosa prima e un dominio con almeno un punto dopo, senza spazi.
    // Non pretende di essere la regola completa dell'RFC: serve a scartare gli errori di battitura più comuni.
    public static bool EmailValida(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return false;
        if (email.Any(c => char.IsWhiteSpace(c) || c is ',' or ';' or '<' or '>')) return false;

        var parti = email.Split('@');
        if (parti.Length != 2 || parti[0].Length == 0) return false;

        var dominio = parti[1];
        return dominio.Contains('.') && !dominio.StartsWith('.') && !dominio.EndsWith('.') && !dominio.Contains("..");
    }
}
