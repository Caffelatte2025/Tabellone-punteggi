using Autodesk.Revit.Attributes;
using Autodesk.Revit.UI;

namespace RevitAssistente.Comandi;

[Transaction(TransactionMode.Manual)]
public class ApriAssistenteCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, Autodesk.Revit.DB.ElementSet elements)
    {
        var pane = commandData.Application.GetDockablePane(App.IdPannello);
        pane.Show();
        return Result.Succeeded;
    }
}
