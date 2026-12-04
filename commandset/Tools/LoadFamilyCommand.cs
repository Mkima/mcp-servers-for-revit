using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RevitMCPCommandSet.Tools
{
    /// <summary>Loads an .rfa, or without a path lists the loaded electrical types.</summary>
    public class LoadFamilyCommand : ToolCommand
    {
        public LoadFamilyCommand(UIApplication uiApp) : base(uiApp) { }

        public override string CommandName => "load_family";

        protected override object Run(UIApplication app, Document doc, JObject args)
        {
            var path = (string)args["path"];
            return path == null ? ElectricalTypes(doc, args) : Load(doc, args, path);
        }

        private static JObject ElectricalTypes(Document doc, JObject args)
        {
            var filter = (string)args["name_contains"];
            var types = new FilteredElementCollector(doc)
                .WherePasses(new ElementMulticategoryFilter(Elec.Categories.ToList()))
                .OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
                .Select(s => new { s, name = $"{s.FamilyName}: {s.Name}" })
                .Where(x => filter == null || Elec.Named(x.name, filter))
                .OrderBy(x => Elec.Num(x.s.Id)).ToList();
            return new JObject
            {
                ["total"] = types.Count,
                ["types"] = new JArray(types.Take((int?)args["limit"] ?? 50).Select(x => new JObject
                {
                    ["type"] = x.name,
                    ["kind"] = Elec.Kind(x.s),
                    ["host"] = Host(x.s.Family)
                }))
            };
        }

        private static string Host(Family family)
        {
            switch (family.FamilyPlacementType)
            {
                case FamilyPlacementType.WorkPlaneBased: return "face";
                case FamilyPlacementType.OneLevelBasedHosted:
                    var behaviour = family.get_Parameter(BuiltInParameter.FAMILY_HOSTING_BEHAVIOR)?.AsInteger();
                    return behaviour == 1 ? "wall" : behaviour == 3 ? "ceiling" : "hosted";
                default: return "none";
            }
        }

        private static JObject Load(Document doc, JObject args, string path)
        {
            if (!File.Exists(path)) throw new ArgumentException($"No file '{path}'.");
            var wanted = (args["types"] as JArray)?.Select(t => (string)t).ToList();
            var names = new List<string>();
            string familyName = null;

            var result = Batch.Run(doc, "Load family", args, new[] { new JObject { ["key"] = path } }, (item, changes) =>
            {
                var before = new HashSet<ElementId>(new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol)).ToElementIds());
                var family = LoadFile(doc, path, wanted);
                familyName = family.Name;

                foreach (var symbol in family.GetFamilySymbolIds().Select(doc.GetElement).Cast<FamilySymbol>()
                             .OrderBy(s => s.Name, StringComparer.Ordinal))
                {
                    names.Add($"{family.Name}: {symbol.Name}");
                    if (!symbol.IsActive) symbol.Activate();
                    (before.Contains(symbol.Id) ? changes.Skipped : changes.Created).Add(Elec.Num(symbol.Id));
                }
            });

            if (familyName != null)
            {
                result["family"] = familyName;
                result["types"] = new JArray(names);
            }
            return result;
        }

        // All types of the file, or only the named ones (for type catalogs).
        private static Family LoadFile(Document doc, string path, List<string> types)
        {
            var options = new ElecLoadOptions();
            Family family = null;
            if (types == null || types.Count == 0)
            {
                doc.LoadFamily(path, options, out family);
            }
            else
            {
                foreach (var type in types)
                    if (doc.LoadFamilySymbol(path, type, options, out var symbol))
                        family = symbol.Family;
            }

            // Revit returns nothing when the same family is already loaded.
            var name = Path.GetFileNameWithoutExtension(path);
            return family
                   ?? new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
                       .FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))
                   ?? throw new InvalidOperationException("Revit did not load the family.");
        }
    }

    internal sealed class ElecLoadOptions : IFamilyLoadOptions
    {
        public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues)
        {
            overwriteParameterValues = false;
            return true;
        }

        public bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source,
            out bool overwriteParameterValues)
        {
            source = FamilySource.Family;
            overwriteParameterValues = false;
            return true;
        }
    }
}
