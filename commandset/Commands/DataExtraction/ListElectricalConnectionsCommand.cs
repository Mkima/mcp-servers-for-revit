using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Services.DataExtraction;
using RevitMCPSDK.API.Base;

namespace RevitMCPCommandSet.Commands.DataExtraction
{
    public class ListElectricalConnectionsCommand : ExternalEventCommandBase
    {
        private ListElectricalConnectionsEventHandler _handler => (ListElectricalConnectionsEventHandler)Handler;

        public override string CommandName => "list_electrical_connections";

        public ListElectricalConnectionsCommand(UIApplication uiApp)
            : base(new ListElectricalConnectionsEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                var roomIdStr = parameters?["room_id"]?.Value<string>();
                var includeInfrastructure = parameters?["include_infrastructure"]?.Value<bool>() ?? true;

                _handler.SetParameters(roomIdStr, includeInfrastructure);

                if (RaiseAndWaitForCompletion(60000))
                {
                    return _handler.ResultInfo;
                }
                else
                {
                    throw new TimeoutException("List electrical connections operation timed out");
                }
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to list electrical connections: {ex.Message}");
            }
        }
    }
}