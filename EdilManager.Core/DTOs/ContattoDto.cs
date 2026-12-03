namespace EdilManager.Core.DTOs;

// Chi ha scritto il contatto: l'utente a mano, oppure è un fornitore (dati ricavati dalle fatture).
public enum OrigineContatto
{
    Manuale = 0,
    Fornitore = 1,
}

// Una voce della rubrica: contatti manuali e fornitori nello stesso elenco.
public class RubricaVoceDto
{
    public OrigineContatto Origine { get; set; }
    public int Id { get; set; }
    public string Nome { get; set; } = string.Empty;
    // Ruolo per i contatti manuali, «P.IVA ...» per i fornitori.
    public string? Dettaglio { get; set; }
    public string? Email { get; set; }
    public string? Telefono { get; set; }
    public string? Note { get; set; }
}

// I campi che l'utente modifica di un contatto manuale.
public class ContattoDto
{
    public string Nome { get; set; } = string.Empty;
    public string? Ruolo { get; set; }
    public string? Email { get; set; }
    public string? Telefono { get; set; }
    public string? Note { get; set; }
}
