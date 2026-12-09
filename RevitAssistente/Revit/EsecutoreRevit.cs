using System.Collections.Concurrent;
using Autodesk.Revit.UI;

namespace RevitAssistente.Revit;

/// <summary>
/// L'API di Revit si può usare solo dal thread principale e dentro un contesto API.
/// La chat lavora in modo asincrono, quindi ogni operazione sul modello viene messa in coda
/// e eseguita da Revit tramite un ExternalEvent. Il chiamante riceve un Task col risultato.
/// </summary>
public class EsecutoreRevit : IExternalEventHandler
{
    private readonly ConcurrentQueue<(Func<UIApplication, string> lavoro, TaskCompletionSource<string> esito)> _coda = new();
    private readonly ExternalEvent _evento;

    public EsecutoreRevit()
    {
        _evento = ExternalEvent.Create(this);
    }

    public Task<string> Esegui(Func<UIApplication, string> lavoro)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _coda.Enqueue((lavoro, tcs));
        _evento.Raise();
        return tcs.Task;
    }

    public void Execute(UIApplication app)
    {
        while (_coda.TryDequeue(out var voce))
        {
            try
            {
                voce.esito.SetResult(voce.lavoro(app));
            }
            catch (Exception ex)
            {
                voce.esito.SetException(ex);
            }
        }
    }

    public string GetName() => "Assistente IA - esecuzione operazioni";
}
