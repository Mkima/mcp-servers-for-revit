using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Tools
{
    /// <summary>Lists stand-ins for real families: DirectShapes and in-place families.</summary>
    public class FindPlaceholdersCommand : ToolCommand
    {
        public FindPlaceholdersCommand(UIApplication uiApp) : base(uiApp) { }

        public override string CommandName => "find_placeholders";

        protected override object Run(UIApplication app, Document doc, JObject args)
        {
            var categories = args["categories"]?.Values<string>().ToList();
            var limit = (int?)args["limit"] ?? 50;

            var shapes = new FilteredElementCollector(doc).OfClass(typeof(DirectShape)).ToElements();
            var inPlace = new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance))
                .Cast<FamilyInstance>().Where(f => f.Symbol.Family.IsInPlace).Cast<Element>();

            var found = shapes.Concat(inPlace)
                .Where(e => categories == null ||
                            categories.Contains(e.Category?.Name, StringComparer.OrdinalIgnoreCase))
                .OrderBy(e => e.Id.GetValue())
                .ToList();

            var counts = new JObject();
            foreach (var group in found.GroupBy(e => e.Category?.Name ?? "").OrderBy(g => g.Key, StringComparer.Ordinal))
                counts[group.Key] = group.Count();

            return new JObject
            {
                ["total"] = found.Count,
                ["by_category"] = counts,
                // [id, kind, category, name, [minX, minY, minZ, maxX, maxY, maxZ]]
                ["rows"] = new JArray(found.Take(limit).Select(e => new JArray(
                    e.Id.GetValue(),
                    e is DirectShape ? "direct_shape" : "in_place",
                    e.Category?.Name,
                    e.Name,
                    Revit.Box(e))))
            };
        }
    }
}
