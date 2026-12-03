using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace EdilManager.Infrastructure.Services;

// Cifra i segreti (la password della posta) con DPAPI: solo lo stesso utente di Windows, sullo stesso computer, può rileggerli.
[SupportedOSPlatform("windows")]
internal static class ProtezioneSegreti
{
    // Rende il blocco cifrato utilizzabile solo da questa applicazione.
    private static readonly byte[] Entropia = Encoding.UTF8.GetBytes("EdilManager.Posta.v1");

    public static string Proteggi(string testo) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(testo), Entropia, DataProtectionScope.CurrentUser));

    public static string Rivela(string protetto)
    {
        try
        {
            return Encoding.UTF8.GetString(
                ProtectedData.Unprotect(Convert.FromBase64String(protetto), Entropia, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            throw new InvalidOperationException(
                "La password della posta salvata non si può leggere (forse le impostazioni arrivano da un altro computer o da un altro utente di Windows). " +
                "Inseriscila di nuovo in Impostazioni.", ex);
        }
    }
}
