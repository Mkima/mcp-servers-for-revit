using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Tools
{
    /// <summary>Sets parameters on many elements; each element is all-or-nothing.</summary>
    public class SetParametersBatchCommand : ToolCommand
    {
        public SetParametersBatchCommand(UIApplication uiApp) : base(uiApp) { }

        public override string CommandName => "set_parameters_batch";

        protected override object Run(UIApplication app, Document doc, JObject args)
        {
            var items = (args["items"] as JArray ?? new JArray()).ToList();
            var ids = args["ids"] as JArray;
            if (ids != null)
            {
                if (args["params"] == null) throw new ArgumentException("'ids' needs 'params'.");
                items.AddRange(ids.Select(id => new JObject { ["id"] = id, ["params"] = args["params"] }));
            }
            if (items.Count == 0) throw new ArgumentException("Give 'items', or 'ids' with 'params'.");

            return Batch.Run(doc, "Set parameters", args, items, (item, changes) =>
            {
                var element = Find(doc, item);
                var values = item["params"] as JObject;
                if (values == null || !values.HasValues) throw new ArgumentException("No 'params'.");
                foreach (var value in values) Revit.SetParameter(element, value.Key, value.Value);
                changes.Changed.Add(element.Id.GetValue());
            });
        }

        private static Element Find(Document doc, JObject item)
        {
            if (item["id"] != null) return Revit.Get(doc, (long)item["id"]);
            var key = (string)item["key"] ?? throw new ArgumentException("An item needs 'id' or 'key'.");
            return Revit.FindByKey(doc, key) ?? throw new ArgumentException($"No element with key '{key}'.");
        }
    }
}
