using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Tools
{
    public sealed class ListViewsCommand : ToolCommand
    {
        public ListViewsCommand(UIApplication uiApp) : base(uiApp) { }

        public override string CommandName => "list_views";

        protected override object Run(UIApplication app, Document doc, JObject args)
        {
            var viewType = (string)args["view_type"];
            var views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                .Where(v => !v.IsTemplate
                            && !(v is ViewSchedule schedule && schedule.IsTitleblockRevisionSchedule)
                            && (viewType == null || string.Equals(v.ViewType.ToString(), viewType,
                                StringComparison.OrdinalIgnoreCase))
                            && ListOutput.NameMatches(args, v.Name))
                .OrderBy(v => v.Id.GetValue())
                .ToList();

            var result = new JObject();
            if (doc.ActiveView != null) result["current"] = doc.ActiveView.Id.GetValue();

            if (ListOutput.SummaryOnly(args))
            {
                result["total"] = views.Count;
                result["view_types"] = ListOutput.Counts(views.Select(v => v.ViewType.ToString()));
                return result;
            }

            var rows = views.Select(v =>
            {
                var row = new JObject
                {
                    ["id"] = v.Id.GetValue(),
                    ["name"] = v.Name,
                    ["type"] = v.ViewType.ToString()
                };
                if (ListOutput.Wants(args, "unique_id")) row["unique_id"] = v.UniqueId;
                return row;
            }).ToList();
            ListOutput.Page(result, "views", rows, args);
            return result;
        }
    }
}
