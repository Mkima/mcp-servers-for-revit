using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Tools
{
    public sealed class GetAvailableFamilyTypesCommand : ToolCommand
    {
        public GetAvailableFamilyTypesCommand(UIApplication uiApp) : base(uiApp) { }

        public override string CommandName => "get_available_family_types";

        protected override object Run(UIApplication app, Document doc, JObject args)
        {
            // Loadable families, and the system types that elements are modelled with.
            var classes = new List<Type>
            {
                typeof(FamilySymbol), typeof(WallType), typeof(FloorType), typeof(RoofType),
                typeof(CurtainSystemType)
            };
            var types = new FilteredElementCollector(doc)
                .WherePasses(new ElementMulticlassFilter(classes))
                .Cast<ElementType>()
                .Where(t => ListOutput.CategoryMatches(args, t.Category)
                            && ListOutput.NameMatches(args, t.FamilyName, t.Name))
                .OrderBy(t => t.Id.GetValue())
                .ToList();

            var result = new JObject();
            if (ListOutput.SummaryOnly(args))
            {
                result["total"] = types.Count;
                result["categories"] = ListOutput.Counts(types.Select(t => t.Category?.Name ?? ""));
                return result;
            }

            var rows = types.Select(t =>
            {
                var row = new JObject { ["id"] = t.Id.GetValue(), ["family"] = t.FamilyName, ["type"] = t.Name };
                if (t.Category != null) row["category"] = t.Category.Name;
                if (ListOutput.Wants(args, "unique_id")) row["unique_id"] = t.UniqueId;
                return row;
            }).ToList();
            ListOutput.Page(result, "types", rows, args);
            return result;
        }
    }
}
