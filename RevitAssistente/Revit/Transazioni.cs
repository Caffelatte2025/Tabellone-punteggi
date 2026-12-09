using Autodesk.Revit.DB;

namespace RevitAssistente.Revit;

public static class Transazioni
{
    /// <summary>
    /// Esegue una modifica in una transazione propria: in Revit sarà un'unica voce
    /// "Assistente IA: ..." annullabile con Ctrl+Z. Gli avvisi non bloccanti vengono
    /// assorbiti per non riempire lo schermo di finestre.
    /// </summary>
    public static string Esegui(Document doc, string nome, Func<string> lavoro)
    {
        using var t = new Transaction(doc, "Assistente IA: " + nome);
        var opzioni = t.GetFailureHandlingOptions();
        opzioni.SetFailuresPreprocessor(new IgnoraAvvisi());
        t.SetFailureHandlingOptions(opzioni);

        t.Start();
        try
        {
            var risultato = lavoro();
            var stato = t.Commit();
            if (stato != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit ha annullato l'operazione (errore nel modello).");
            return risultato;
        }
        catch
        {
            if (t.HasStarted() && !t.HasEnded()) t.RollBack();
            throw;
        }
    }

    private class IgnoraAvvisi : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor fa)
        {
            foreach (var f in fa.GetFailureMessages())
            {
                if (f.GetSeverity() == FailureSeverity.Warning) fa.DeleteWarning(f);
            }
            return FailureProcessingResult.Continue;
        }
    }
}
