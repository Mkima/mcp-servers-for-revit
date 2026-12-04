using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Tools
{
    /// <summary>Filtered, compact element rows sorted by id.</summary>
    public class QueryElementsCommand : ToolCommand
    {
        public QueryElementsCommand(UIApplication uiApp) : base(uiApp) { }

        public override string CommandName => "query_elements";

        protected override object Run(UIApplication app, Document doc, JObject args)
        {
            var ids = args["ids"]?.ToObject<List<long>>();
            var missing = ids?.Where(id => doc.GetElement(Revit.Id(id)) == null).ToList();

            var found = Collect(doc, args, ids?.Except(missing).Select(Revit.Id).ToList())
                .OrderBy(e => e.Id.GetValue())
                .ToList();

            var result = new JObject { ["total"] = found.Count };
            if (missing?.Count > 0) result["missing"] = new JArray(missing);

            if ((bool?)args["summary_only"] ?? false)
            {
                var counts = new JObject();
                foreach (var group in found.GroupBy(e => e.Category?.Name ?? "(none)")
                             .OrderBy(g => g.Key, StringComparer.Ordinal))
                    counts[group.Key] = group.Count();
                result["categories"] = counts;
                return result;
            }

            var fields = args["fields"]?.ToObject<string[]>() ?? new[] { "category", "name" };
            result["elements"] = new JArray(found.Take((int?)args["limit"] ?? 50).Select(e => Row(doc, e, fields)));
            return result;
        }

        private static IEnumerable<Element> Collect(Document doc, JObject args, List<ElementId> ids)
        {
            // A collector built from ids rejects an empty set.
            if (ids != null && ids.Count == 0) return Enumerable.Empty<Element>();

            var collector = ids == null ? new FilteredElementCollector(doc) : new FilteredElementCollector(doc, ids);
            var key = (string)args["key"];
            var explicitElements = ids != null || key != null;

            // A collector needs a filter. Types are listed only when asked for by id or key.
            if (explicitElements)
                collector.WherePasses(new LogicalOrFilter(
                    new ElementIsElementTypeFilter(false), new ElementIsElementTypeFilter(true)));
            else
                collector.WhereElementIsNotElementType();

            var category = (string)args["category"];
            if (category != null) collector.OfCategoryId(CategoryId(doc, category));

            if (args["bbox"] is JArray b)
            {
                var outline = new Outline(
                    Revit.Point(new JArray(b[0], b[1], b[2])),
                    Revit.Point(new JArray(b[3], b[4], b[5])));
                collector.WherePasses(new BoundingBoxIntersectsFilter(outline));
            }

            IEnumerable<Element> elements = collector;
            if (!explicitElements) elements = elements.Where(e => e.Category != null);
            if (key != null) elements = elements.Where(e => Revit.GetKey(e) == key);

            if ((string)args["level"] is string levelName)
            {
                var levelId = Revit.FindLevel(doc, levelName).Id;
                elements = elements.Where(e => LevelId(doc, e) == levelId);
            }

            if ((string)args["name_contains"] is string text)
                elements = elements.Where(e => Contains(Name(doc, e), text) || Contains(e.Name, text));

            return elements;
        }

        private static ElementId CategoryId(Document doc, string name)
        {
            if (name.StartsWith("OST_", StringComparison.OrdinalIgnoreCase) &&
                Enum.TryParse(name, true, out BuiltInCategory builtIn))
                return new ElementId(builtIn);

            return doc.Settings.Categories.Cast<Category>()
                       .FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))?.Id
                   ?? throw new ArgumentException($"No category '{name}'.");
        }

        private static JObject Row(Document doc, Element element, string[] fields)
        {
            var row = new JObject { ["id"] = element.Id.GetValue() };
            var type = doc.GetElement(element.GetTypeId());
            foreach (var field in fields)
            {
                JToken value;
                switch (field)
                {
                    case "id": continue;
                    case "category": value = element.Category?.Name; break;
                    case "name": value = Name(doc, element); break;
                    case "level": value = doc.GetElement(LevelId(doc, element))?.Name; break;
                    case "bbox": value = Revit.Box(element); break;
                    case "key": value = Revit.GetKey(element); break;
                    default:
                        value = Value(element.LookupParameter(field) ?? type?.LookupParameter(field));
                        break;
                }
                var empty = value == null || value is JValue v && (v.Value == null || "".Equals(v.Value));
                if (!empty) row[field] = value;
            }
            return row;
        }

        // "Family: Type" for elements named after their type, otherwise the element's own name.
        private static string Name(Document doc, Element element)
        {
            var type = doc.GetElement(element.GetTypeId()) as ElementType;
            return type != null && type.Name == element.Name ? $"{type.FamilyName}: {type.Name}" : element.Name;
        }

        private static ElementId LevelId(Document doc, Element element)
        {
            if (element.LevelId != ElementId.InvalidElementId) return element.LevelId;

            // Hosted and face-based families often keep their level only in a parameter or the host.
            foreach (var builtIn in new[]
                     {
                         BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM,
                         BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM
                     })
            {
                var id = element.get_Parameter(builtIn)?.AsElementId();
                if (id != null && id != ElementId.InvalidElementId) return id;
            }

            var host = (element as FamilyInstance)?.Host;
            return host is Level ? host.Id : host?.LevelId ?? ElementId.InvalidElementId;
        }

        // Same units as Revit.SetParameter; other unit types come back as Revit's display text.
        private static JToken Value(Parameter parameter)
        {
            if (parameter == null || !parameter.HasValue) return null;
            switch (parameter.StorageType)
            {
                case StorageType.String: return parameter.AsString();
                case StorageType.Integer: return parameter.AsInteger();
                case StorageType.ElementId:
                    var id = parameter.AsElementId();
                    return id == ElementId.InvalidElementId ? null : (JToken)id.GetValue();
                case StorageType.Double: break;
                default: return null;
            }

            var spec = parameter.Definition.GetDataType();
            var number = parameter.AsDouble();
            if (spec == SpecTypeId.Length) return Revit.Metres(number);
            if (spec == SpecTypeId.Area) return Math.Round(number * 0.3048 * 0.3048, 3);
            if (spec == SpecTypeId.Volume) return Math.Round(number * 0.3048 * 0.3048 * 0.3048, 3);
            if (spec == SpecTypeId.Angle) return Math.Round(number * 180 / Math.PI, 3);
            if (spec == SpecTypeId.Number) return Math.Round(number, 6);
            return parameter.AsValueString();
        }

        private static bool Contains(string value, string text) =>
            value.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
