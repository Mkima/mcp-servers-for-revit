using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Tools
{
    /// <summary>
    /// Element counts by category, level and type. The filters apply to those three; the header
    /// counts describe the whole model.
    /// </summary>
    public sealed class AnalyzeModelStatisticsCommand : ToolCommand
    {
        public AnalyzeModelStatisticsCommand(UIApplication uiApp) : base(uiApp) { }

        public override string CommandName => "analyze_model_statistics";

        protected override object Run(UIApplication app, Document doc, JObject args)
        {
            var elements = new FilteredElementCollector(doc).WhereElementIsNotElementType().ToElements();
            var types = new Dictionary<ElementId, ElementType>();
            var families = new HashSet<string>();
            var categories = new List<string>();
            var levelCounts = new Dictionary<ElementId, int>();
            var typeCounts = new Dictionary<(ElementId Type, string Category), int>();

            foreach (var element in elements)
            {
                if (element is FamilyInstance instance && instance.Symbol?.Family != null)
                    families.Add(instance.Symbol.Family.Name);

                var category = element.Category;
                if (category == null || !ListOutput.CategoryMatches(args, category)) continue;

                var typeId = element.GetTypeId();
                if (!types.TryGetValue(typeId, out var type))
                    types[typeId] = type = doc.GetElement(typeId) as ElementType;
                if (!ListOutput.NameMatches(args, type?.FamilyName, type?.Name)) continue;

                categories.Add(category.Name);
                levelCounts.TryGetValue(element.LevelId, out var onLevel);
                levelCounts[element.LevelId] = onLevel + 1;
                if (type == null) continue;
                var key = (typeId, category.Name);
                typeCounts.TryGetValue(key, out var count);
                typeCounts[key] = count + 1;
            }

            var result = new JObject
            {
                ["document"] = doc.Title,
                ["elements"] = elements.Count,
                ["element_types"] = new FilteredElementCollector(doc).WhereElementIsElementType().GetElementCount(),
                ["families"] = families.Count,
                ["views"] = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                    .Count(v => !v.IsTemplate),
                ["sheets"] = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).GetElementCount(),
                ["categories"] = ListOutput.Counts(categories),
                ["levels"] = new JArray(new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
                    .OrderBy(l => l.ProjectElevation)
                    .Select(l => new JObject
                    {
                        ["name"] = l.Name,
                        ["elevation"] = Revit.Metres(l.ProjectElevation),
                        ["elements"] = levelCounts.TryGetValue(l.Id, out var n) ? n : 0
                    }))
            };
            if (ListOutput.SummaryOnly(args)) return result;

            var rows = typeCounts
                .OrderBy(t => t.Key.Type.GetValue())
                .Select(t => new JObject
                {
                    ["id"] = t.Key.Type.GetValue(),
                    ["category"] = t.Key.Category,
                    ["family"] = types[t.Key.Type].FamilyName,
                    ["type"] = types[t.Key.Type].Name,
                    ["count"] = t.Value
                })
                .ToList();
            ListOutput.Page(result, "types", rows, args);
            return result;
        }
    }
}
