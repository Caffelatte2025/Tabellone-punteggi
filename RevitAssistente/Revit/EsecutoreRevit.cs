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
    private readonly ConcurrentQueue<Action<UIApplication>> _coda = new();
    private readonly ExternalEvent _evento;

    public EsecutoreRevit()
    {
        _evento = ExternalEvent.Create(this);
    }

    public Task<T> Esegui<T>(Func<UIApplication, T> lavoro)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _coda.Enqueue(app =>
        {
            try { tcs.SetResult(lavoro(app)); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        _evento.Raise();
        return tcs.Task;
    }

    public void Execute(UIApplication app)
    {
        while (_coda.TryDequeue(out var lavoro)) lavoro(app);
    }

    public string GetName() => "Assistente IA - esecuzione operazioni";
}
