using System;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Tools
{
    /// <summary>
    /// Shared helpers. Tools take and return metres, relative to the project's ±0.00.
    /// </summary>
    public static class Revit
    {
        private const double MetresPerFoot = 0.3048;

        public static double Feet(double metres) => metres / MetresPerFoot;

        public static double Metres(double feet) => Math.Round(feet * MetresPerFoot, 3);

        /// <summary>[x, y] or [x, y, z] in metres.</summary>
        public static XYZ Point(JToken value)
        {
            var a = value as JArray;
            if (a == null || a.Count < 2) throw new ArgumentException("A point is [x, y] or [x, y, z] in metres.");
            return new XYZ(Feet((double)a[0]), Feet((double)a[1]), a.Count > 2 ? Feet((double)a[2]) : 0);
        }

        public static JArray Json(XYZ point) => new JArray(Metres(point.X), Metres(point.Y), Metres(point.Z));

        /// <summary>[minX, minY, minZ, maxX, maxY, maxZ] in metres, or null.</summary>
        public static JArray Box(Element element)
        {
            var box = element.get_BoundingBox(null);
            if (box == null) return null;
            return new JArray(Json(box.Min).Concat(Json(box.Max)));
        }

#if REVIT2024_OR_GREATER
        public static ElementId Id(long value) => new ElementId(value);
#else
        public static ElementId Id(long value) => new ElementId((int)value);
#endif

        public static Element Get(Document doc, long id) =>
            doc.GetElement(Id(id)) ?? throw new ArgumentException($"No element {id}.");

        /// <summary>Finds a loaded type by "Family: Type" or by type name, and activates it.</summary>
        public static ElementType FindType(Document doc, string name, BuiltInCategory? category = null)
        {
            var collector = new FilteredElementCollector(doc).WhereElementIsElementType();
            if (category != null) collector = collector.OfCategory(category.Value);
            var types = collector.Cast<ElementType>().ToList();

            var matches = types.Where(t => Same($"{t.FamilyName}: {t.Name}", name)).ToList();
            if (matches.Count == 0) matches = types.Where(t => Same(t.Name, name)).ToList();
            if (matches.Count == 0) throw new ArgumentException($"Type '{name}' is not loaded.");
            if (matches.Count > 1)
                throw new ArgumentException($"Type '{name}' is ambiguous: use \"Family: Type\".");

            if (matches[0] is FamilySymbol symbol && !symbol.IsActive) symbol.Activate();
            return matches[0];
        }

        public static Level FindLevel(Document doc, string name) =>
            new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
                .FirstOrDefault(l => Same(l.Name, name))
            ?? throw new ArgumentException($"No level '{name}'.");

        /// <summary>
        /// Sets an instance parameter. Numbers are metres, m², m³ or degrees where the parameter
        /// has that unit; text is parsed by Revit for other numeric parameters.
        /// </summary>
        public static void SetParameter(Element element, string name, JToken value)
        {
            var parameter = element.LookupParameter(name)
                            ?? throw new ArgumentException($"No parameter '{name}'.");
            if (parameter.IsReadOnly) throw new ArgumentException($"Parameter '{name}' is read-only.");

            bool ok;
            switch (parameter.StorageType)
            {
                case StorageType.String:
                    ok = parameter.Set(Convert.ToString(((JValue)value).Value, CultureInfo.InvariantCulture));
                    break;
                case StorageType.Integer:
                    ok = parameter.Set(value.Type == JTokenType.Boolean ? ((bool)value ? 1 : 0) : (int)value);
                    break;
                case StorageType.ElementId:
                    ok = parameter.Set(Id((long)value));
                    break;
                default:
                    ok = value.Type == JTokenType.String
                        ? parameter.SetValueString((string)value)
                        : parameter.Set(ToInternal(parameter, (double)value));
                    break;
            }
            if (!ok) throw new ArgumentException($"Revit rejected the value of '{name}'.");
        }

        private static double ToInternal(Parameter parameter, double value)
        {
            var spec = parameter.Definition.GetDataType();
            if (spec == SpecTypeId.Length) return Feet(value);
            if (spec == SpecTypeId.Area) return value / (MetresPerFoot * MetresPerFoot);
            if (spec == SpecTypeId.Volume) return value / (MetresPerFoot * MetresPerFoot * MetresPerFoot);
            if (spec == SpecTypeId.Angle) return value * Math.PI / 180;
            return value;
        }

        // The caller's stable key, stored on the element so that re-running updates it.
        private static readonly Guid KeySchemaId = new Guid("6f3c2b0a-8d4e-4b7a-9a1e-2c5d7f8e9a01");

        private static Schema KeySchema()
        {
            var schema = Schema.Lookup(KeySchemaId);
            if (schema != null) return schema;
            var builder = new SchemaBuilder(KeySchemaId);
            builder.SetSchemaName("McpKey");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.AddSimpleField("Key", typeof(string));
            return builder.Finish();
        }

        public static string GetKey(Element element)
        {
            var entity = element.GetEntity(KeySchema());
            return entity.IsValid() ? entity.Get<string>("Key") : null;
        }

        public static void SetKey(Element element, string key)
        {
            var entity = new Entity(KeySchema());
            entity.Set("Key", key);
            element.SetEntity(entity);
        }

        public static Element FindByKey(Document doc, string key) =>
            new FilteredElementCollector(doc)
                .WherePasses(new ExtensibleStorageFilter(KeySchema().GUID))
                .FirstOrDefault(e => GetKey(e) == key);

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
