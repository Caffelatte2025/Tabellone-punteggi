namespace RevitAssistente.IA;

/// <summary>Immagine allegata a un messaggio (screenshot, foto, vista di Revit), già ridimensionata.</summary>
public record Allegato(byte[] Dati, string TipoMime, string Nome)
{
    public string Base64 => Convert.ToBase64String(Dati);
}
