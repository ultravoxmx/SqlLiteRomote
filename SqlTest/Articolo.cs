namespace SqlTest;

public sealed class Articolo
{
    public int Id { get; set; }
    public string Nome { get; set; } = string.Empty;
    public double Prezzo { get; set; }
    public DateTime CreatoIl { get; set; }
    public byte[]? Immagine { get; set; }
}
