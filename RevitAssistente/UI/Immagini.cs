using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RevitAssistente.IA;

namespace RevitAssistente.UI;

/// <summary>Conversione e ridimensionamento delle immagini allegate.</summary>
public static class Immagini
{
    /// <summary>Lato massimo in pixel: oltre non migliora la lettura e aumenta solo il peso della richiesta.</summary>
    private const int LatoMassimo = 1600;

    public static Allegato DaBitmap(BitmapSource origine, string nome)
    {
        BitmapSource bmp = origine;
        var lato = Math.Max(bmp.PixelWidth, bmp.PixelHeight);
        if (lato > LatoMassimo)
        {
            var scala = LatoMassimo / (double)lato;
            bmp = new TransformedBitmap(bmp, new ScaleTransform(scala, scala));
        }
        // Gli screenshot dagli appunti a volte hanno un canale alfa vuoto: convertiamo in RGB opaco
        if (bmp.Format != PixelFormats.Bgr24 && bmp.Format != PixelFormats.Bgr32)
            bmp = new FormatConvertedBitmap(bmp, PixelFormats.Bgr32, null, 0);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return new Allegato(ms.ToArray(), "image/png", nome);
    }

    public static Allegato DaByte(byte[] dati, string nome)
    {
        using var ms = new MemoryStream(dati);
        var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        return DaBitmap(decoder.Frames[0], nome);
    }

    /// <summary>Oltre questa dimensione le API rifiutano gli allegati inviati direttamente nella richiesta.</summary>
    private const long MaxPdf = 18 * 1024 * 1024;

    public static Allegato DaFile(string percorso)
    {
        if (EPdf(percorso))
        {
            var info = new FileInfo(percorso);
            if (info.Length > MaxPdf)
                throw new InvalidOperationException($"il PDF pesa {info.Length / 1024 / 1024} MB, il massimo è 18 MB. Estrai solo le tavole che servono.");
            return new Allegato(File.ReadAllBytes(percorso), "application/pdf", Path.GetFileName(percorso));
        }
        return DaByte(File.ReadAllBytes(percorso), Path.GetFileName(percorso));
    }

    public static bool EPdf(string percorso) => Path.GetExtension(percorso).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
    public static bool EDwg(string percorso) => Path.GetExtension(percorso).Equals(".dwg", StringComparison.OrdinalIgnoreCase);
    public static bool EAllegabile(string percorso) => EImmagine(percorso) || EPdf(percorso);

    public static Allegato? DaAppunti()
    {
        if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } img) return DaBitmap(img, "Immagine incollata");
        if (Clipboard.ContainsFileDropList())
        {
            var file = Clipboard.GetFileDropList().Cast<string>().FirstOrDefault(EAllegabile);
            if (file != null) return DaFile(file);
        }
        return null;
    }

    public static bool EImmagine(string percorso) =>
        new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" }
            .Contains(Path.GetExtension(percorso).ToLowerInvariant());

    public static BitmapImage Miniatura(Allegato a, int altezza = 60)
    {
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.DecodePixelHeight = altezza;
        bi.StreamSource = new MemoryStream(a.Dati);
        bi.EndInit();
        bi.Freeze();
        return bi;
    }
}
