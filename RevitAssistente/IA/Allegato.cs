namespace RevitAssistente.IA;

/// <summary>Allegato a un messaggio: immagine (screenshot, foto, vista di Revit, già ridimensionata) o PDF.</summary>
public record Allegato(byte[] Dati, string TipoMime, string Nome)
{
    public bool EPdf => TipoMime == "application/pdf";

    public string Base64 => Convert.ToBase64String(Dati);
}
