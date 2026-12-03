using EdilManager.Core.DTOs;

namespace EdilManager.Core.Entities;

// L'ultimo destinatario scelto per una funzione di invio (es. «presenze mensili»): la volta dopo l'app lo ripropone.
// Una riga per funzione. Il riferimento è un contatto o un fornitore; se nel frattempo è stato eliminato il suggerimento sparisce.
public class UltimoDestinatario
{
    public int Id { get; set; }
    public string Funzione { get; set; } = string.Empty;
    public OrigineContatto Origine { get; set; }
    public int RiferimentoId { get; set; }
}
