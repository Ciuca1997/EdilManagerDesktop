using System.Security.Cryptography;
using System.Text.Json;

namespace EdilManager.Infrastructure.Services;

// Un file che l'importazione non ha potuto leggere: la copia è nella cartella degli scarti (Percorso).
// Errore = true se il problema è imprevisto (file illeggibile, errore del database), false se il file non è una fattura valida.
public record Scarto(string NomeFile, string Percorso, string Motivo, bool Errore, DateTime Data, string Origine, long Dimensione);

// Cartella fissa con una copia di ogni file scartato dall'importazione (<cartella>\<nome file>) e, per ognuno, un piccolo file con
// il motivo, la data e il percorso di origine (<cartella>\info\<nome file>.json). Gli originali non vengono mai toccati.
// Un file è riconosciuto dal contenuto (SHA-256): scartarlo di nuovo ne aggiorna il motivo invece di duplicarlo, e se in seguito
// viene importato con successo (per esempio dopo un miglioramento del parser) esce dall'elenco.
public class ScartiService(string cartella)
{
    private sealed record Metadati(string Hash, string Motivo, bool Errore, DateTime Data, string Origine);
    private sealed record Voce(string NomeFile, Metadati Meta);

    private const string SottocartellaInfo = "info";
    private static readonly JsonSerializerOptions OpzioniJson = new() { WriteIndented = true };

    private readonly object _gate = new();
    private Dictionary<string, Voce>? _indice; // hash del contenuto -> voce

    public string Cartella => cartella;
    private string CartellaInfo => Path.Combine(cartella, SottocartellaInfo);

    // Registra (o aggiorna) uno scarto. Non lancia mai: se la copia non riesce restituisce un avviso, perché un problema qui
    // non deve far fallire l'importazione.
    public string? Registra(string origine, string motivo, bool errore)
    {
        try
        {
            lock (_gate)
            {
                var completo = Path.GetFullPath(origine);
                if (Dentro(completo, Path.GetFullPath(cartella))) return null; // è già una copia degli scarti

                var hash = CalcolaHash(completo);
                var indice = Indice();
                var meta = new Metadati(hash, motivo, errore, DateTime.Now, completo);

                if (indice.TryGetValue(hash, out var esistente) && File.Exists(Path.Combine(cartella, esistente.NomeFile)))
                {
                    Salva(esistente.NomeFile, meta);
                    indice[hash] = esistente with { Meta = meta };
                    return null;
                }

                Directory.CreateDirectory(CartellaInfo);
                var nome = NomeLibero(Path.GetFileName(completo));
                File.Copy(completo, Path.Combine(cartella, nome));
                Salva(nome, meta);
                indice[hash] = new Voce(nome, meta);
                return null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or JsonException)
        {
            return $"Non sono riuscito a copiare il file nella cartella degli scarti ({cartella}): {ex.Message}";
        }
    }

    // Da chiamare quando un file è stato importato con successo: se era tra gli scarti, non lo è più.
    public void RimuoviSeImportato(string percorso)
    {
        try
        {
            lock (_gate)
            {
                var indice = Indice();
                if (indice.Count == 0) return;
                var completo = Path.GetFullPath(percorso);
                if (Dentro(completo, Path.GetFullPath(cartella))) return;
                if (indice.TryGetValue(CalcolaHash(completo), out var voce)) Rimuovi(voce);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Rimuovere uno scarto già risolto è solo una pulizia: se non riesce resta nell'elenco e si elimina a mano.
        }
    }

    // Quanti scarti ci sono (rilegge la cartella, come Elenco, ma senza leggere le dimensioni dei file).
    public int Conteggio()
    {
        lock (_gate)
        {
            _indice = Carica();
            return _indice.Count;
        }
    }

    // Gli scarti, dal più recente. Rilegge la cartella: file cancellati o aggiunti a mano si vedono subito.
    public List<Scarto> Elenco()
    {
        lock (_gate)
        {
            _indice = Carica();
            return _indice.Values
                .Select(v =>
                {
                    var percorso = Path.Combine(cartella, v.NomeFile);
                    return new Scarto(v.NomeFile, percorso, v.Meta.Motivo, v.Meta.Errore, v.Meta.Data, v.Meta.Origine,
                        new FileInfo(percorso).Length);
                })
                .OrderByDescending(s => s.Data).ThenBy(s => s.NomeFile, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    // Elimina la copia e il suo motivo. L'originale non si tocca. Lancia IOException se il file è in uso.
    public void Elimina(string nomeFile)
    {
        lock (_gate)
        {
            var indice = Indice();
            if (indice.Values.FirstOrDefault(v => v.NomeFile == nomeFile) is { } voce) Rimuovi(voce);
        }
    }

    // Elimina tutti gli scarti e restituisce quanti ne ha eliminati.
    public int EliminaTutti()
    {
        lock (_gate)
        {
            var voci = Indice().Values.ToList();
            foreach (var voce in voci) Rimuovi(voce);
            return voci.Count;
        }
    }

    private void Rimuovi(Voce voce)
    {
        var file = Path.Combine(cartella, voce.NomeFile);
        if (File.Exists(file)) File.Delete(file);
        var info = PercorsoInfo(voce.NomeFile);
        if (File.Exists(info)) File.Delete(info);
        Indice().Remove(voce.Meta.Hash);
    }

    private Dictionary<string, Voce> Indice() => _indice ??= Carica();

    // Legge i file «info». Quelli senza più il file accanto (cancellato a mano) vengono ripuliti.
    private Dictionary<string, Voce> Carica()
    {
        var indice = new Dictionary<string, Voce>();
        if (!Directory.Exists(CartellaInfo)) return indice;

        foreach (var info in Directory.EnumerateFiles(CartellaInfo, "*.json"))
        {
            try
            {
                var nome = Path.GetFileNameWithoutExtension(info); // "fattura.pdf.json" -> "fattura.pdf"
                var meta = JsonSerializer.Deserialize<Metadati>(File.ReadAllText(info));
                if (meta is null || !File.Exists(Path.Combine(cartella, nome)))
                {
                    File.Delete(info);
                    continue;
                }
                indice[meta.Hash] = new Voce(nome, meta);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // un file «info» rovinato si ignora: la copia resta nella cartella ma non compare in elenco
            }
        }
        return indice;
    }

    private void Salva(string nomeFile, Metadati meta)
    {
        Directory.CreateDirectory(CartellaInfo);
        File.WriteAllText(PercorsoInfo(nomeFile), JsonSerializer.Serialize(meta, OpzioniJson));
    }

    private string PercorsoInfo(string nomeFile) => Path.Combine(CartellaInfo, nomeFile + ".json");

    // "fattura.pdf" -> "fattura (2).pdf" se esiste già un file diverso con quel nome.
    private string NomeLibero(string nome)
    {
        Directory.CreateDirectory(cartella);
        if (!File.Exists(Path.Combine(cartella, nome))) return nome;

        var radice = Path.GetFileNameWithoutExtension(nome);
        var estensione = Path.GetExtension(nome);
        for (var i = 2; ; i++)
        {
            var candidato = $"{radice} ({i}){estensione}";
            if (!File.Exists(Path.Combine(cartella, candidato))) return candidato;
        }
    }

    private static string CalcolaHash(string percorso)
    {
        using var stream = File.OpenRead(percorso);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static bool Dentro(string percorso, string radice) =>
        percorso.StartsWith(Path.TrimEndingDirectorySeparator(radice) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
}
