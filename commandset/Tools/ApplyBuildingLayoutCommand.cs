using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Tools
{
    /// <summary>
    /// Adds, updates and deletes building elements by key. Only the fields given on an item are changed.
    /// </summary>
    public class ApplyBuildingLayoutCommand : ToolCommand
    {
        // Creation order: hosts before what they host.
        private static readonly string[] Kinds = { "level", "wall", "floor", "door", "window", "ceiling", "room" };

        public ApplyBuildingLayoutCommand(UIApplication uiApp) : base(uiApp) { }

        public override string CommandName => "apply_building_layout";

        protected override object Run(UIApplication app, Document doc, JObject args)
        {
            var items = (args["items"] as JArray ?? throw new ArgumentException("items is required."))
                .Cast<JObject>()
                // Deletions first, hosted elements before their hosts.
                .OrderBy(i => IsDelete(i) ? -Rank(i) - 1 : Rank(i));

            return Batch.Run(doc, "Building layout", args, items, (item, changes) => Apply(doc, item, changes));
        }

        private static bool IsDelete(JObject item) => (bool?)item["delete"] ?? false;

        private static int Rank(JObject item) => Array.IndexOf(Kinds, (string)item["kind"]);

        private static void Apply(Document doc, JObject item, Changes changes)
        {
            var key = (string)item["key"] ?? throw Need("key");
            var kind = (string)item["kind"];
            if (Rank(item) < 0) throw new ArgumentException($"Unknown kind '{kind}'.");

            // 'id' adopts an existing element under this key.
            var element = item["id"] != null ? Revit.Get(doc, (long)item["id"]) : Revit.FindByKey(doc, key);
            if (element == null && kind == "level")
            {
                var name = (string)item["name"] ?? key;
                element = new FilteredElementCollector(doc).OfClass(typeof(Level))
                    .FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
            }
            if (element != null && !IsKind(element, kind))
                throw new ArgumentException($"Element {element.Id.GetValue()} is not a {kind}.");

            if (IsDelete(item))
            {
                if (element == null) throw new ArgumentException($"No element with key '{key}'.");
                Delete(doc, element, changes);
                return;
            }

            var oldId = element?.Id;
            var hosted = element == null ? new List<long>() : Hosted(doc, element);
            Element result;
            switch (kind)
            {
                case "level": result = ApplyLevel(doc, item, (Level)element, key); break;
                case "wall": result = ApplyWall(doc, item, (Wall)element); break;
                case "door": result = ApplyOpening(doc, item, (FamilyInstance)element, BuiltInCategory.OST_Doors); break;
                case "window": result = ApplyOpening(doc, item, (FamilyInstance)element, BuiltInCategory.OST_Windows); break;
                case "room": result = ApplyRoom(doc, item, (Room)element); break;
                default: result = ApplySurface(doc, item, element, kind); break;
            }

            Revit.SetKey(result, key);
            if (item["params"] is JObject parameters)
                foreach (var p in parameters.Properties())
                    Revit.SetParameter(result, p.Name, p.Value);

            if (oldId == null) changes.Created.Add(result.Id.GetValue());
            else if (oldId == result.Id) changes.Changed.Add(result.Id.GetValue());
            else
            {
                // Replaced: the old element and anything it hosted are gone.
                changes.Deleted.Add(oldId.GetValue());
                changes.Deleted.AddRange(hosted);
                changes.Created.Add(result.Id.GetValue());
            }
        }

        private static bool IsKind(Element element, string kind)
        {
            switch (kind)
            {
                case "level": return element is Level;
                case "wall": return element is Wall;
                case "floor": return element is Floor;
                case "ceiling": return element is Ceiling;
                case "room": return element is Room;
                default:
                    var category = kind == "door" ? BuiltInCategory.OST_Doors : BuiltInCategory.OST_Windows;
                    return element is FamilyInstance && element.Category.Id == new ElementId(category);
            }
        }

        private static List<long> Hosted(Document doc, Element host) =>
            new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>()
                .Where(f => f.Host?.Id == host.Id)
                .Select(f => f.Id.GetValue()).OrderBy(id => id).ToList();

        // Floors and ceilings are not deleted from under their fixtures. A wall takes its inserts along.
        private static void RequireNoHosted(Document doc, Element element)
        {
            var hosted = Hosted(doc, element);
            if (hosted.Count > 0 && (element is Floor || element is Ceiling))
                throw new InvalidOperationException(
                    $"Element {element.Id.GetValue()} hosts {string.Join(",", hosted)}: move or delete them first.");
        }

        private static void Delete(Document doc, Element element, Changes changes)
        {
            RequireNoHosted(doc, element);
            var ids = new List<long> { element.Id.GetValue() };
            ids.AddRange(Hosted(doc, element));
            doc.Delete(element.Id);
            changes.Deleted.AddRange(ids);
        }

        private static Level ApplyLevel(Document doc, JObject item, Level level, string key)
        {
            var elevation = (double?)item["elevation"];
            var name = (string)item["name"];
            if (level == null)
            {
                level = Level.Create(doc, Revit.Feet(elevation ?? throw Need("elevation")));
                level.Name = name ?? key;
                var planType = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>().FirstOrDefault(t => t.ViewFamily == ViewFamily.FloorPlan);
                if (planType != null) ViewPlan.Create(doc, planType.Id, level.Id);
            }
            else if (name != null && level.Name != name) level.Name = name;

            if (elevation != null)
                level.Elevation += Revit.Feet(elevation.Value) - level.ProjectElevation;
            return level;
        }

        private static Wall ApplyWall(Document doc, JObject item, Wall wall)
        {
            var type = TypeOf(doc, item, BuiltInCategory.OST_Walls);
            var level = LevelOf(doc, (string)item["level"]);
            var height = (double?)item["height"];
            var top = LevelOf(doc, (string)item["top"]);
            var offset = (double?)item["base_offset"];

            if (wall == null)
            {
                if (level == null) throw Need("level");
                if (height == null && top == null) throw Need("height or top");
                var z = level.ProjectElevation;
                var line = Line.CreateBound(
                    AtZ(Revit.Point(item["from"]), z), AtZ(Revit.Point(item["to"]), z));
                wall = Wall.Create(doc, line, (type ?? throw Need("type")).Id, level.Id,
                    Revit.Feet(height ?? 3), 0, false, false);
            }
            else
            {
                if (type != null && wall.GetTypeId() != type.Id) wall.ChangeTypeId(type.Id);
                if (level != null) wall.get_Parameter(BuiltInParameter.WALL_BASE_CONSTRAINT).Set(level.Id);
                if (item["from"] != null || item["to"] != null)
                {
                    var location = (LocationCurve)wall.Location;
                    var a = location.Curve.GetEndPoint(0);
                    var b = location.Curve.GetEndPoint(1);
                    location.Curve = Line.CreateBound(
                        item["from"] == null ? a : AtZ(Revit.Point(item["from"]), a.Z),
                        item["to"] == null ? b : AtZ(Revit.Point(item["to"]), a.Z));
                }
            }

            if (top != null) wall.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE).Set(top.Id);
            else if (height != null)
            {
                wall.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE).Set(ElementId.InvalidElementId);
                wall.get_Parameter(BuiltInParameter.WALL_USER_HEIGHT_PARAM).Set(Revit.Feet(height.Value));
            }
            if (offset != null) wall.get_Parameter(BuiltInParameter.WALL_BASE_OFFSET).Set(Revit.Feet(offset.Value));
            return wall;
        }

        private static FamilyInstance ApplyOpening(Document doc, JObject item, FamilyInstance existing,
            BuiltInCategory category)
        {
            var type = (FamilySymbol)TypeOf(doc, item, category);
            var host = item["host"] == null ? existing?.Host as Wall : HostWall(doc, item["host"]);
            if (host == null) throw Need("host");
            var level = LevelOf(doc, (string)item["level"])
                        ?? (Level)doc.GetElement(existing?.LevelId ?? host.LevelId);

            var at = item["at"] != null
                ? Revit.Point(item["at"])
                : ((LocationPoint)existing?.Location)?.Point ?? throw Need("at");
            var curve = ((LocationCurve)host.Location).Curve;
            var flat = AtZ(at, curve.GetEndPoint(0).Z);
            var point = curve.Project(flat).XYZPoint;
            if (point.DistanceTo(flat) > Revit.Feet(0.5))
                throw new ArgumentException("'at' is more than 0.5 m from the host wall.");

            var sill = (double?)item["sill"];
            var handFlipped = (bool?)item["hand_flipped"];
            var facingFlipped = (bool?)item["facing_flipped"];
            var instance = existing;

            // A hosted instance cannot change wall or level: replace it, keeping what it had.
            if (existing != null && (existing.Host.Id != host.Id || existing.LevelId != level.Id))
            {
                type = type ?? existing.Symbol;
                var old = existing.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM);
                if (sill == null && old != null) sill = Revit.Metres(old.AsDouble());
                handFlipped = handFlipped ?? existing.HandFlipped;
                facingFlipped = facingFlipped ?? existing.FacingFlipped;
                doc.Delete(existing.Id);
                instance = null;
            }

            if (instance == null)
            {
                if (type == null) throw Need("type");
                if (!type.IsActive) type.Activate();
                instance = doc.Create.NewFamilyInstance(AtZ(point, level.ProjectElevation), type, host, level,
                    StructuralType.NonStructural);
            }
            else
            {
                if (type != null && instance.GetTypeId() != type.Id) instance.Symbol = type;
                if (item["at"] != null)
                {
                    var location = (LocationPoint)instance.Location;
                    location.Point = AtZ(point, location.Point.Z);
                }
            }

            if (sill != null)
                instance.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM).Set(Revit.Feet(sill.Value));

            doc.Regenerate();
            if (handFlipped != null && instance.HandFlipped != handFlipped && !instance.flipHand())
                throw new InvalidOperationException("This family cannot flip its hand.");
            if (facingFlipped != null && instance.FacingFlipped != facingFlipped && !instance.flipFacing())
                throw new InvalidOperationException("This family cannot flip its facing.");
            return instance;
        }

        /// <summary>Floor or ceiling. A different outline or level replaces the element.</summary>
        private static Element ApplySurface(Document doc, JObject item, Element existing, string kind)
        {
            var category = kind == "floor" ? BuiltInCategory.OST_Floors : BuiltInCategory.OST_Ceilings;
            var offsetParameter = kind == "floor"
                ? BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM
                : BuiltInParameter.CEILING_HEIGHTABOVELEVEL_PARAM;
            var type = TypeOf(doc, item, category);
            var level = LevelOf(doc, (string)item["level"]);
            var offset = (double?)item["offset"];
            var loops = Loops(item);

            var replace = existing != null &&
                          ((level != null && level.Id != existing.LevelId) ||
                           (loops != null && !SameOutline(doc, existing, loops)));

            var element = existing;
            if (existing == null || replace)
            {
                if (loops == null) throw Need("outline");
                var typeId = type?.Id ?? existing?.GetTypeId() ?? throw Need("type");
                level = level ?? (existing == null ? throw Need("level") : (Level)doc.GetElement(existing.LevelId));
                if (existing != null)
                {
                    RequireNoHosted(doc, existing);
                    offset = offset ?? Revit.Metres(existing.get_Parameter(offsetParameter).AsDouble());
                    doc.Delete(existing.Id);
                }
                element = CreateSurface(doc, kind, loops, typeId, level);
            }
            else if (type != null && existing.GetTypeId() != type.Id) existing.ChangeTypeId(type.Id);

            if (offset != null) element.get_Parameter(offsetParameter).Set(Revit.Feet(offset.Value));
            return element;
        }

        private static Element CreateSurface(Document doc, string kind, List<List<XYZ>> loops, ElementId typeId,
            Level level)
        {
#if REVIT2022_OR_GREATER
            var curveLoops = loops.Select(points =>
            {
                var loop = new CurveLoop();
                for (var i = 0; i < points.Count; i++)
                    loop.Append(Line.CreateBound(
                        AtZ(points[i], level.ProjectElevation),
                        AtZ(points[(i + 1) % points.Count], level.ProjectElevation)));
                return loop;
            }).ToList();

            return kind == "floor"
                ? (Element)Floor.Create(doc, curveLoops, typeId, level.Id)
                : Ceiling.Create(doc, curveLoops, typeId, level.Id);
#else
            throw new NotSupportedException("Floors and ceilings need Revit 2022 or later.");
#endif
        }

        // Outer loop first, then holes. Null when the item has no outline.
        private static List<List<XYZ>> Loops(JObject item)
        {
            if (item["outline"] == null) return null;
            var loops = new JArray { item["outline"] };
            if (item["holes"] is JArray holes)
                foreach (var hole in holes) loops.Add(hole);

            return loops.Select(loop =>
            {
                var points = loop.Select(Revit.Point).ToList();
                if (points.Count > 1 && Corner(points[0]) == Corner(points[points.Count - 1]))
                    points.RemoveAt(points.Count - 1);
                if (points.Count < 3) throw new ArgumentException("An outline needs at least three points.");
                return points;
            }).ToList();
        }

        private static string Corner(XYZ p) => $"{Revit.Metres(p.X):F3},{Revit.Metres(p.Y):F3}";

        private static bool SameOutline(Document doc, Element element, List<List<XYZ>> loops)
        {
            var sketch = element.GetDependentElements(new ElementClassFilter(typeof(Sketch)))
                .Select(doc.GetElement).OfType<Sketch>().FirstOrDefault();
            if (sketch == null) return false;

            var current = new HashSet<string>(sketch.Profile.Cast<CurveArray>()
                .SelectMany(loop => loop.Cast<Curve>())
                .Select(curve => Corner(curve.GetEndPoint(0))));
            return current.SetEquals(loops.SelectMany(loop => loop).Select(Corner));
        }

        private static Room ApplyRoom(Document doc, JObject item, Room room)
        {
            var level = LevelOf(doc, (string)item["level"]);
            doc.Regenerate();
            if (room == null)
            {
                var at = Revit.Point(item["at"] ?? throw Need("at"));
                room = doc.Create.NewRoom(level ?? throw Need("level"), new UV(at.X, at.Y));
            }
            else
            {
                if (level != null && level.Id != room.LevelId)
                    throw new InvalidOperationException("A room cannot change level: delete it and add it again.");
                if (item["at"] != null)
                {
                    var location = room.Location as LocationPoint
                                   ?? throw new InvalidOperationException("The room is unplaced: delete it first.");
                    var at = Revit.Point(item["at"]);
                    var delta = AtZ(at, location.Point.Z) - location.Point;
                    if (delta.GetLength() > 0.001) location.Move(delta);
                }
            }

            if (item["name"] != null) room.get_Parameter(BuiltInParameter.ROOM_NAME).Set((string)item["name"]);
            if (item["number"] != null) room.get_Parameter(BuiltInParameter.ROOM_NUMBER).Set((string)item["number"]);
            return room;
        }

        private static ElementType TypeOf(Document doc, JObject item, BuiltInCategory category) =>
            item["type"] == null ? null : Revit.FindType(doc, (string)item["type"], category);

        // A level item's key or a level name.
        private static Level LevelOf(Document doc, string name) =>
            name == null ? null : Revit.FindByKey(doc, name) as Level ?? Revit.FindLevel(doc, name);

        // A wall item's key or an element id.
        private static Wall HostWall(Document doc, JToken host)
        {
            var element = host.Type == JTokenType.Integer
                ? Revit.Get(doc, (long)host)
                : Revit.FindByKey(doc, (string)host);
            return element as Wall ?? throw new ArgumentException($"No wall '{host}'.");
        }

        private static XYZ AtZ(XYZ point, double z) => new XYZ(point.X, point.Y, z);

        private static ArgumentException Need(string field) => new ArgumentException($"'{field}' is required.");
    }
}
