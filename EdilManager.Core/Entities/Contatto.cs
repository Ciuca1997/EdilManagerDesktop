namespace EdilManager.Core.Entities;

// Un contatto inserito a mano (commercialista, consulente, banca...). I fornitori non sono qui: stanno in Fornitore.
public class Contatto
{
    public int Id { get; set; }
    public string Nome { get; set; } = string.Empty;
    public string? Ruolo { get; set; }
    public string? Email { get; set; }
    public string? Telefono { get; set; }
    public string? Note { get; set; }
}
