using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.ExtensibleStorage;
using Newtonsoft.Json.Linq;

namespace RevitMCPCommandSet.Tools
{
    // What the electrical tools read from the model. Lengths here are in feet.

    /// <summary>Electrical data Revit has no parameter for: device use and IP, circuit phase.</summary>
    internal static class ElecData
    {
        private static readonly Guid SchemaId = new Guid("b1d7c9e4-52a8-4f0e-9c3b-7a41d2e6f805");

        private static Schema Schema_()
        {
            var schema = Schema.Lookup(SchemaId);
            if (schema != null) return schema;
            var builder = new SchemaBuilder(SchemaId);
            builder.SetSchemaName("McpElectrical");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            foreach (var field in new[] { "Use", "Ip", "Phase" }) builder.AddSimpleField(field, typeof(string));
            return builder.Finish();
        }

        public static string Get(Element element, string field)
        {
            var entity = element.GetEntity(Schema_());
            var value = entity.IsValid() ? entity.Get<string>(field) : null;
            return string.IsNullOrEmpty(value) ? null : value;
        }

        /// <summary>Returns false when the value is already stored.</summary>
        public static bool Set(Element element, string field, string value)
        {
            if (value == null || Get(element, field) == value) return false;
            var entity = element.GetEntity(Schema_());
            if (!entity.IsValid()) entity = new Entity(Schema_());
            entity.Set(field, value);
            element.SetEntity(entity);
            return true;
        }
    }

    internal static class Elec
    {
        public const string CircuitPrefix = "circuit:";

        private static readonly Dictionary<BuiltInCategory, string> Kinds = new Dictionary<BuiltInCategory, string>
        {
            { BuiltInCategory.OST_ElectricalFixtures, "outlet" },
            { BuiltInCategory.OST_LightingDevices, "switch" },
            { BuiltInCategory.OST_LightingFixtures, "light" },
            { BuiltInCategory.OST_ElectricalEquipment, "panel" },
            { BuiltInCategory.OST_DataDevices, "data" },
            { BuiltInCategory.OST_CommunicationDevices, "comm" },
            { BuiltInCategory.OST_TelephoneDevices, "phone" },
            { BuiltInCategory.OST_SecurityDevices, "security" },
            { BuiltInCategory.OST_FireAlarmDevices, "fire_alarm" },
        };

        public static IEnumerable<BuiltInCategory> Categories => Kinds.Keys;

        public static string Kind(Element element)
        {
            if (element.Category == null) return null;
            return Kinds.TryGetValue((BuiltInCategory)(int)Num(element.Category.Id), out var kind) ? kind : null;
        }

#if REVIT2024_OR_GREATER
        public static long Num(ElementId id) => id.Value;
#else
        public static long Num(ElementId id) => id.IntegerValue;
#endif

        public static string TypeName(FamilyInstance i) => $"{i.Symbol.FamilyName}: {i.Symbol.Name}";

        public static bool Named(string name, params string[] words) =>
            name != null && words.Any(w => name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);

        public static XYZ Flat(XYZ p, double z = 0) => new XYZ(p.X, p.Y, z);

        /// <summary>The direction a device looks: the face normal when face-based.</summary>
        public static XYZ Facing(FamilyInstance i) => i.HostFace != null ? i.GetTransform().BasisZ : i.FacingOrientation;

        public static ElectricalSystem Circuit(FamilyInstance i) =>
            i.MEPModel?.GetElectricalSystems()?
                .Where(s => s.SystemType == ElectricalSystemType.PowerCircuit)
                .OrderBy(s => Num(s.Id)).FirstOrDefault();

        public static string CircuitLabel(ElectricalSystem system)
        {
            var key = Revit.GetKey(system);
            if (key != null && key.StartsWith(CircuitPrefix)) return key.Substring(CircuitPrefix.Length);
            return $"{system.PanelName}/{system.CircuitNumber}";
        }

        public static string SwitchId(Element element)
        {
            var value = element.get_Parameter(BuiltInParameter.RBS_ELEC_SWITCH_ID_PARAM)?.AsString();
            return string.IsNullOrEmpty(value) ? null : value;
        }

        public static void Put(JObject target, string name, object value)
        {
            if (value == null || value is JArray a && a.Count == 0) return;
            target[name] = value as JToken ?? JToken.FromObject(value);
        }

        public static JArray Xy(XYZ p) => new JArray(Revit.Metres(p.X), Revit.Metres(p.Y));

        public static JArray Range(double a, double b) => new JArray(Revit.Metres(a), Revit.Metres(b));
    }

    /// <summary>A family instance with its plan box.</summary>
    internal sealed class ElecItem
    {
        public FamilyInstance Instance;
        public string Name;
        public XYZ Min, Max;

        public long Id => Elec.Num(Instance.Id);
        public XYZ Centre => (Min + Max) / 2;
        public double[] Box => new[] { Min.X, Min.Y, Max.X, Max.Y };

        /// <summary>Plan distance from a point to the box; 0 inside.</summary>
        public double Distance(XYZ p)
        {
            var dx = Math.Max(0, Math.Max(Min.X - p.X, p.X - Max.X));
            var dy = Math.Max(0, Math.Max(Min.Y - p.Y, p.Y - Max.Y));
            return Math.Sqrt(dx * dx + dy * dy);
        }

        public string Wet =>
            Elec.Named(Name, "sink", "basin", "lavatory", "vanity", "כיור") ? "sink"
            : Elec.Named(Name, "toilet", "wc", "אסלה") ? "toilet"
            : Elec.Named(Name, "tub", "shower", "אמבט", "מקלח")
              || Elec.Named(Name, "bath") && !Elec.Named(Name, "bathroom") ? "bath" : null;

        public bool IsBed => Elec.Named(Name, "bed", "מיטה") && !Elec.Named(Name, "bedside", "bedroom");
    }

    /// <summary>A straight piece of a room's boundary; offsets run from <see cref="From"/>.</summary>
    internal sealed class ElecSegment
    {
        public int N;
        public Element Host;
        public XYZ From, To, Inward;

        public Wall Wall => Host as Wall;
        public double Length => From.DistanceTo(To);
        public XYZ Dir => (To - From).Normalize();
        public double Along(XYZ p) => (Elec.Flat(p) - From).DotProduct(Dir);
        public double Off(XYZ p) => (Elec.Flat(p) - From).DotProduct(Inward);
        public XYZ At(double offset, double z) => Elec.Flat(From + Dir * offset, z);

        /// <summary>Extent of a box along the segment, if the box stands against it.</summary>
        public bool Touches(ElecItem item, out double a, out double b)
        {
            var corners = new[]
            {
                item.Min, item.Max, new XYZ(item.Min.X, item.Max.Y, 0), new XYZ(item.Max.X, item.Min.Y, 0)
            };
            a = Math.Max(0, corners.Min(c => Along(c)));
            b = Math.Min(Length, corners.Max(c => Along(c)));
            var near = corners.Min(c => Off(c));
            return b - a > Revit.Feet(0.05) && near < Revit.Feet(0.1) && corners.Max(c => Off(c)) > 0;
        }
    }

    internal sealed class ElecOpening
    {
        public ElecItem Item;
        public ElecSegment Segment;
        public double A, B;          // jambs, as offsets
        public double? Latch;        // offset of the latch jamb, when a swing arc shows it
        public bool SwingsIn;
        public double Sill;
    }

    /// <summary>Collects the model once per command.</summary>
    internal sealed class ElecScene
    {
        public Document Doc { get; }
        public List<ElecItem> Doors { get; }
        public List<ElecItem> Windows { get; }
        public List<ElecItem> Furnishings { get; }
        public List<FamilyInstance> Devices { get; }
        public List<Room> Rooms { get; }
        private readonly Dictionary<long, ElecRoom> _rooms = new Dictionary<long, ElecRoom>();

        public ElecScene(Document doc)
        {
            Doc = doc;
            Doors = Items(BuiltInCategory.OST_Doors);
            Windows = Items(BuiltInCategory.OST_Windows);
            Furnishings = Items(BuiltInCategory.OST_Furniture, BuiltInCategory.OST_FurnitureSystems,
                BuiltInCategory.OST_Casework, BuiltInCategory.OST_SpecialityEquipment,
                BuiltInCategory.OST_PlumbingFixtures, BuiltInCategory.OST_MechanicalEquipment);
            Devices = Items(Elec.Categories.ToArray()).Select(i => i.Instance)
                .Where(i => i.Location is LocationPoint).ToList();
            Rooms = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Rooms)
                .WhereElementIsNotElementType().Cast<Room>().Where(r => r.Area > 0)
                .OrderBy(r => Elec.Num(r.Id)).ToList();
        }

        private List<ElecItem> Items(params BuiltInCategory[] categories) =>
            new FilteredElementCollector(Doc)
                .WherePasses(new ElementMulticategoryFilter(categories.ToList()))
                .OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>()
                .Where(i => i.SuperComponent == null)
                .Select(i => new { i, box = i.get_BoundingBox(null) })
                .Where(x => x.box != null)
                .Select(x => new ElecItem { Instance = x.i, Name = Elec.TypeName(x.i), Min = x.box.Min, Max = x.box.Max })
                .OrderBy(x => x.Id).ToList();

        public ElecRoom Of(Room room)
        {
            var id = Elec.Num(room.Id);
            if (!_rooms.TryGetValue(id, out var result)) _rooms[id] = result = new ElecRoom(this, room);
            return result;
        }

        /// <summary>Rooms by id, number or name; all rooms when none are named.</summary>
        public List<ElecRoom> Select(JToken names) =>
            names is JArray list && list.Count > 0
                ? list.Select(n => Find((string)n)).ToList()
                : Rooms.Select(Of).ToList();

        public ElecRoom Find(string name)
        {
            var matches = Rooms.Where(r => r.Id.ToString() == name).ToList();
            if (matches.Count == 0)
                matches = Rooms.Where(r => string.Equals(r.Number, name, StringComparison.OrdinalIgnoreCase)
                                           || string.Equals(ElecRoom.NameOf(r), name, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            if (matches.Count == 0) throw new ArgumentException($"No room '{name}'.");
            if (matches.Count > 1)
                throw new ArgumentException($"Room '{name}' is ambiguous: use an id ({string.Join(",", matches.Select(r => r.Id))}).");
            return Of(matches[0]);
        }
    }

    internal sealed class ElecRoom
    {
        public Room Room { get; }
        public string Name { get; }
        public double Z { get; }
        public List<XYZ> Boundary { get; } = new List<XYZ>();
        public List<ElecSegment> Segments { get; } = new List<ElecSegment>();
        public List<ElecOpening> Doors { get; }
        public List<ElecOpening> Windows { get; }
        public List<ElecItem> Items { get; }
        public List<FamilyInstance> Devices { get; }
        private readonly ElecScene _scene;

        public static string NameOf(Room room) => room.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? "";

        public ElecRoom(ElecScene scene, Room room)
        {
            _scene = scene;
            Room = room;
            Name = NameOf(room);
            Z = room.Level.ProjectElevation;
            ReadBoundary();
            Doors = Openings(scene.Doors, true);
            Windows = Openings(scene.Windows, false);
            Items = scene.Furnishings
                .Where(i => i.Max.Z > Z - Revit.Feet(0.1) && i.Min.Z < Z + Revit.Feet(3) && Contains(i.Centre))
                .ToList();
            Devices = scene.Devices.Where(Holds).ToList();
        }

        public bool IsBathroom =>
            Elec.Named(Name, "bath", "shower", "wc", "toilet", "רחצה", "אמבט", "מקלח", "שירותים")
            || Items.Any(i => i.Wet == "bath" || i.Wet == "toilet");

        public bool Contains(XYZ p) => Room.IsPointInRoom(Elec.Flat(p, Z + Revit.Feet(1)));

        // A wall device sits on or inside the wall face, so probe in front of it.
        private bool Holds(FamilyInstance device)
        {
            var p = ((LocationPoint)device.Location).Point;
            if (p.Z < Z - Revit.Feet(0.1) || p.Z > Z + Math.Max(Room.UnboundedHeight, Revit.Feet(2.5)) + Revit.Feet(0.3))
                return false;
            var facing = Elec.Flat(Elec.Facing(device));
            if (facing.GetLength() < 0.5) return Contains(p);
            return new[] { 0.05, 0.2 }.Any(d => Contains(p + facing * Revit.Feet(d)));
        }

        private void ReadBoundary()
        {
            var loops = Room.GetBoundarySegments(new SpatialElementBoundaryOptions());
            if (loops == null) return;
            for (var l = 0; l < loops.Count; l++)
            {
                var loop = loops[l];
                var merged = new List<ElecSegment>();
                foreach (var edge in loop)
                {
                    var curve = edge.GetCurve();
                    var from = Elec.Flat(curve.GetEndPoint(0));
                    if (l == 0) Boundary.Add(from); // the outer loop
                    if (!(curve is Line)) continue; // curved walls take no devices
                    var next = new ElecSegment
                    {
                        Host = _scene.Doc.GetElement(edge.ElementId),
                        From = from,
                        To = Elec.Flat(curve.GetEndPoint(1))
                    };
                    var last = merged.LastOrDefault();
                    if (last != null && Joins(last, next)) last.To = next.To;
                    else merged.Add(next);
                }
                if (merged.Count > 1 && Joins(merged.Last(), merged[0]))
                {
                    merged[0].From = merged.Last().From;
                    merged.RemoveAt(merged.Count - 1);
                }
                foreach (var segment in merged)
                {
                    segment.N = Segments.Count;
                    var left = XYZ.BasisZ.CrossProduct(segment.Dir);
                    var probe = (segment.From + segment.To) / 2 + left * Revit.Feet(0.05);
                    segment.Inward = Contains(probe) ? left : -left;
                    Segments.Add(segment);
                }
            }
        }

        private static bool Joins(ElecSegment a, ElecSegment b) =>
            a.Host?.Id == b.Host?.Id && a.To.DistanceTo(b.From) < 0.01 && a.Dir.DotProduct(b.Dir) > 0.999;

        /// <summary>The segment a point is on, within the thickness of a wall.</summary>
        public ElecSegment SegmentAt(XYZ p) =>
            Segments.Where(s => s.Along(p) >= -0.01 && s.Along(p) <= s.Length + 0.01
                                && Math.Abs(s.Off(p)) < Revit.Feet(0.35))
                .OrderBy(s => Math.Abs(s.Off(p))).FirstOrDefault();

        private List<ElecOpening> Openings(List<ElecItem> candidates, bool doors)
        {
            var result = new List<ElecOpening>();
            foreach (var item in candidates)
            {
                var host = item.Instance.Host as Wall;
                var location = (item.Instance.Location as LocationPoint)?.Point;
                if (host == null || location == null || Math.Abs(item.Min.Z - Z) > Revit.Feet(2.5)) continue;
                var segment = Segments.FirstOrDefault(s => s.Host?.Id == host.Id
                    && s.Along(location) > 0 && s.Along(location) < s.Length
                    && Math.Abs(s.Off(location)) < host.Width + Revit.Feet(0.1));
                if (segment == null) continue;

                var width = Width(item, segment);
                var middle = segment.Along(location);
                var opening = new ElecOpening
                {
                    Item = item, Segment = segment, A = middle - width / 2, B = middle + width / 2,
                    Sill = item.Min.Z - Z
                };
                if (doors) ReadSwing(opening);
                result.Add(opening);
            }
            return result;
        }

        private static double Width(ElecItem item, ElecSegment segment)
        {
            foreach (var id in new[] { BuiltInParameter.DOOR_WIDTH, BuiltInParameter.WINDOW_WIDTH, BuiltInParameter.FAMILY_WIDTH_PARAM })
            {
                var value = item.Instance.Symbol.get_Parameter(id)?.AsDouble() ?? item.Instance.get_Parameter(id)?.AsDouble();
                if (value > 0) return value.Value;
            }
            return Math.Abs((item.Max - item.Min).DotProduct(segment.Dir));
        }

        // The hinge is the centre of the plan swing arc. Hand orientation depends on how a family
        // was drawn, so without an arc (sliding, double doors) the latch side stays unknown.
        private void ReadSwing(ElecOpening door)
        {
            var plan = new FilteredElementCollector(_scene.Doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                .Where(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan && v.GenLevel?.Id == Room.Level.Id)
                .OrderBy(v => Elec.Num(v.Id)).FirstOrDefault();
            if (plan == null) return;

            var width = door.B - door.A;
            var arc = Arcs(door.Item.Instance.get_Geometry(new Options { View = plan }))
                .Where(a => a.IsBound && a.Radius > width * 0.6 && a.Radius < width * 1.2)
                .OrderByDescending(a => a.Radius).FirstOrDefault();
            if (arc == null) return;

            var hinge = door.Segment.Along(arc.Center);
            var near = Math.Min(Math.Abs(hinge - door.A), Math.Abs(hinge - door.B));
            if (near > Revit.Feet(0.15)) return;
            door.Latch = Math.Abs(hinge - door.A) < Math.Abs(hinge - door.B) ? door.B : door.A;
            door.SwingsIn = door.Segment.Off(arc.Evaluate(0.5, true)) > 0;
        }

        private static IEnumerable<Arc> Arcs(GeometryElement geometry)
        {
            if (geometry == null) yield break;
            foreach (var part in geometry)
            {
                if (part is Arc arc) yield return arc;
                if (part is GeometryInstance instance)
                    foreach (var nested in Arcs(instance.GetInstanceGeometry()))
                        yield return nested;
            }
        }

        public bool Tall(ElecItem item) => item.Max.Z - Z > Revit.Feet(1.5) && item.Min.Z - Z < Revit.Feet(0.5);

        /// <summary>Wall stretches not taken by doors, floor-length windows or tall furniture.</summary>
        public List<double[]> Free(ElecSegment segment)
        {
            var taken = Doors.Concat(Windows.Where(w => w.Sill < Revit.Feet(0.4)))
                .Where(o => o.Segment == segment).Select(o => new[] { o.A, o.B }).ToList();
            foreach (var item in Items.Where(Tall))
                if (segment.Touches(item, out var a, out var b))
                    taken.Add(new[] { a, b });

            var free = new List<double[]>();
            var start = 0.0;
            foreach (var span in taken.OrderBy(t => t[0]))
            {
                if (span[0] - start > Revit.Feet(0.1)) free.Add(new[] { start, span[0] });
                start = Math.Max(start, span[1]);
            }
            if (segment.Length - start > Revit.Feet(0.1)) free.Add(new[] { start, segment.Length });
            return free;
        }

        public bool HasWardrobe => Items.Any(IsWardrobe);

        private bool IsWardrobe(ElecItem item) =>
            item.Max.Z - Z > Revit.Feet(1.8) && Elec.Named(item.Name, "wardrobe", "closet", "ארון");

        /// <summary>Centre of the ceiling that is clear of wardrobes: where the one ceiling light goes.</summary>
        public XYZ LightPoint()
        {
            if (Boundary.Count > 0)
            {
                double x0 = Boundary.Min(p => p.X), x1 = Boundary.Max(p => p.X);
                double y0 = Boundary.Min(p => p.Y), y1 = Boundary.Max(p => p.Y);
                double left = x0, right = x1, bottom = y0, top = y1, near = Revit.Feet(0.15);
                foreach (var w in Items.Where(IsWardrobe))
                {
                    if (w.Max.X - w.Min.X < w.Max.Y - w.Min.Y)
                    {
                        if (w.Min.X - x0 < near) left = Math.Max(left, w.Max.X);
                        if (x1 - w.Max.X < near) right = Math.Min(right, w.Min.X);
                    }
                    else
                    {
                        if (w.Min.Y - y0 < near) bottom = Math.Max(bottom, w.Max.Y);
                        if (y1 - w.Max.Y < near) top = Math.Min(top, w.Min.Y);
                    }
                }
                var centre = new XYZ((left + right) / 2, (bottom + top) / 2, Z);
                if (Contains(centre)) return centre;
            }
            return Elec.Flat(((LocationPoint)Room.Location).Point, Z);
        }

        public Ceiling CeilingAt(XYZ p) =>
            new FilteredElementCollector(_scene.Doc).OfClass(typeof(Ceiling)).Cast<Ceiling>()
                .Select(c => new { c, box = c.get_BoundingBox(null) })
                .Where(x => x.box != null && x.box.Min.X <= p.X && x.box.Max.X >= p.X
                            && x.box.Min.Y <= p.Y && x.box.Max.Y >= p.Y
                            && x.box.Min.Z > Z + Revit.Feet(1.8) && x.box.Min.Z < Z + Revit.Feet(6))
                .OrderBy(x => x.box.Min.Z).Select(x => x.c).FirstOrDefault();

        public double CeilingHeight(XYZ p)
        {
            var ceiling = CeilingAt(p);
            return ceiling != null ? ceiling.get_BoundingBox(null).Min.Z - Z : Room.UnboundedHeight;
        }
    }
}
