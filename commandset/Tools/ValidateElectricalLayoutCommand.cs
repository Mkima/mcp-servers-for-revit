using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RevitMCPCommandSet.Tools
{
    /// <summary>The computable rules of the residential electrical directives. Reports violations only.</summary>
    public class ValidateElectricalLayoutCommand : ToolCommand
    {
        public ValidateElectricalLayoutCommand(UIApplication uiApp) : base(uiApp) { }

        public override string CommandName => "validate_electrical_layout";

        protected override object Run(UIApplication app, Document doc, JObject args)
        {
            var check = new ElecCheck(new ElecScene(doc));
            var rooms = check.Scene.Select(args["rooms"]).OrderBy(r => Elec.Num(r.Room.Id)).ToList();
            foreach (var room in rooms) check.Room(room);
            // Whole-project rules only make sense over every room.
            check.Circuits(rooms, !(args["rooms"] is JArray named && named.Count > 0));

            var wanted = (args["rules"] as JArray)?.Select(r => (string)r).ToList();
            var found = check.Found.Where(v => wanted == null || wanted.Count == 0 || wanted.Contains((string)v["rule"]))
                .OrderBy(v => (string)v["rule"], StringComparer.Ordinal).ToList();
            return new JObject
            {
                ["total"] = found.Count,
                ["violations"] = new JArray(found.Take((int?)args["limit"] ?? 50))
            };
        }
    }

    internal sealed class ElecCheck
    {
        public ElecScene Scene { get; }
        public List<JObject> Found { get; } = new List<JObject>();

        public ElecCheck(ElecScene scene) => Scene = scene;

        // Mounting heights above the floor, metres.
        private static readonly Dictionary<string, double[]> Heights = new Dictionary<string, double[]>
        {
            { "outlet", new[] { 0.30, 0.40 } }, { "switch", new[] { 1.10, 1.20 } }, { "panel", new[] { 1.40, 1.70 } },
            { "bedside", new[] { 0.65, 0.75 } }, { "counter", new[] { 1.10, 1.20 } }, { "tv", new[] { 1.20, 1.50 } },
            { "media", new[] { 0.30, 0.40 } }, { "vanity", new[] { 1.10, 1.30 } }, { "washer", new[] { 1.00, 1.10 } },
            { "sconce", new[] { 1.80, 2.00 } }, { "mirror", new[] { 1.90, 2.10 } },
            { "intercom", new[] { 1.40, 1.50 } }, { "step", new[] { 0.25, 0.30 } }
        };

        private static bool IsDedicated(Element e)
        {
            var use = ElecData.Get(e, "Use");
            return use == "dedicated" || use == "washer";
        }

        // Appliances that must not have a socket behind them.
        private static bool BuiltIn(ElecItem i) =>
            Elec.Named(i.Name, "oven", "dishwasher", "washing", "washer", "dryer", "תנור", "מדיח", "כביסה", "מייבש");

        private static bool NeedsFeed(ElecItem i) => i.Wet == null && (BuiltIn(i) || Elec.Named(i.Name,
            "cooktop", "hob", "microwave", "fridge", "refrigerator", "boiler", "water heater", "כיריים", "מקרר", "דוד"));

        private static int Ip(FamilyInstance d)
        {
            var text = ElecData.Get(d, "Ip") ?? d.LookupParameter("IP Rating")?.AsString()
                       ?? d.Symbol.LookupParameter("IP Rating")?.AsString() ?? "";
            return int.TryParse(new string(text.Where(char.IsDigit).ToArray()), out var value) ? value : 0;
        }

        private static string M(double feet) => Revit.Metres(feet).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

        private void Add(string rule, ElecRoom room, Element element, string message)
        {
            var row = new JObject { ["rule"] = rule };
            if (room != null) row["room"] = room.Name;
            if (element != null)
            {
                var key = Revit.GetKey(element);
                if (key == null) row["id"] = Elec.Num(element.Id);
                else row["key"] = key.StartsWith(Elec.CircuitPrefix) ? key.Substring(Elec.CircuitPrefix.Length) : key;
            }
            row["msg"] = message;
            Found.Add(row);
        }

        public void Room(ElecRoom room)
        {
            var bathroom = room.IsBathroom;
            var balcony = Elec.Named(room.Name, "balcony", "terrace", "מרפסת");

            foreach (var device in room.Devices)
            {
                var kind = Elec.Kind(device);
                var use = ElecData.Get(device, "Use");
                var point = ((LocationPoint)device.Location).Point;
                var height = point.Z - room.Z;
                var segment = room.SegmentAt(point);
                var socketOrSwitch = kind == "outlet" || kind == "switch";

                Height(room, device, kind, use, height);
                if (kind == "switch" && use == null && segment != null) Latch(room, device, segment, segment.Along(point));
                if (kind == "panel") Panel(room, device, point, segment);

                foreach (var wet in room.Items.Where(i => i.Wet == "bath" || i.Wet == "sink"))
                {
                    var distance = wet.Distance(point);
                    if (distance >= Revit.Feet(0.6)) continue;
                    if (wet.Wet == "sink")
                    {
                        if (kind == "outlet" && (bathroom || Ip(device) < 44))
                            Add("sink", room, device, $"{M(distance)} m from sink {wet.Id}" + (bathroom ? "" : ", not IP44"));
                    }
                    else if (height < Revit.Feet(2.25))
                    {
                        var required = distance < 0.001 ? 65 : 44;
                        if (socketOrSwitch)
                            Add("wet_zone", room, device, $"{kind} {M(distance)} m from bath/shower {wet.Id} (min 0.6)");
                        else if (kind == "light" && Ip(device) < required)
                            Add("wet_zone", room, device, $"light needs IP{required} at bath/shower {wet.Id}");
                    }
                }

                if (Ip(device) < 44 && (bathroom && kind == "outlet" || balcony && (kind == "outlet" || kind == "light")))
                    Add("ip", room, device, $"{kind} in {(bathroom ? "bathroom" : "balcony")} needs IP44");

                if (socketOrSwitch) Behind(room, device, use, point, height);

                if ((kind == "outlet" || kind == "light") && Elec.Circuit(device) == null)
                    Add("circuit", room, device, "not on a circuit");
            }

            Spacing(room);
            TwoWay(room);
            Feeds(room);
            LightCentre(room);
        }

        private void Height(ElecRoom room, FamilyInstance device, string kind, string use, double height)
        {
            if (use == "dedicated" || !Heights.TryGetValue(use ?? kind, out var range)) return;
            if (kind == "panel")
            {
                var box = device.get_BoundingBox(null);
                if (box != null) height = (box.Min.Z + box.Max.Z) / 2 - room.Z;
            }
            if (height < Revit.Feet(range[0] - 0.006) || height > Revit.Feet(range[1] + 0.006))
                Add("height", room, device, $"{use ?? kind} at {M(height)} m, expected {range[0]:0.00}-{range[1]:0.00}");
        }

        private void Latch(ElecRoom room, FamilyInstance device, ElecSegment segment, double offset)
        {
            var door = room.Doors.Where(d => d.Segment == segment && d.Latch != null)
                .OrderBy(d => Math.Max(0, Math.Max(d.A - offset, offset - d.B))).FirstOrDefault();
            if (door == null) return;
            var jamb = Math.Abs(offset - door.A) < Math.Abs(offset - door.B) ? door.A : door.B;
            var distance = Math.Abs(offset - jamb);
            if (distance > Revit.Feet(1)) return; // not this door's switch

            if (Math.Abs(jamb - door.Latch.Value) > 0.001)
                Add("latch", room, device, $"on the hinge side of door {door.Item.Id}");
            else if (offset > door.A && offset < door.B || distance < Revit.Feet(0.14) || distance > Revit.Feet(0.21))
                Add("latch", room, device, $"{M(distance)} m from latch jamb of door {door.Item.Id}, expected 0.15-0.20");
        }

        private void Behind(ElecRoom room, FamilyInstance device, string use, XYZ point, double height)
        {
            foreach (var item in room.Items.Where(i => point.Z < i.Max.Z && i.Wet == null))
            {
                if (BuiltIn(item) && item.Distance(point) < Revit.Feet(0.1))
                    Add("behind", room, device, $"behind appliance {item.Id} ({item.Name})");
                // A dedicated feed may sit behind its own appliance, e.g. a fridge.
                else if (use != "dedicated" && room.Tall(item) && point.Z > item.Min.Z && item.Distance(point) < Revit.Feet(0.02))
                    Add("behind", room, device, $"hidden behind tall unit {item.Id} ({item.Name})");
            }
        }

        // Living and dining: an outlet for every 3 m of uninterrupted wall.
        private void Spacing(ElecRoom room)
        {
            if (!Elec.Named(room.Name, "living", "dining", "salon", "סלון", "אוכל")) return;
            var outlets = room.Devices.Where(d => Elec.Kind(d) == "outlet")
                .Select(d => ((LocationPoint)d.Location).Point).ToList();
            foreach (var segment in room.Segments.Where(s => s.Wall != null))
                foreach (var free in room.Free(segment))
                {
                    var needed = (int)Math.Floor(Revit.Metres(free[1] - free[0]) / 3.0);
                    var have = outlets.Count(p => room.SegmentAt(p) == segment
                                                  && segment.Along(p) >= free[0] && segment.Along(p) <= free[1]);
                    if (have < needed)
                        Add("spacing", room, null,
                            $"seg {segment.N} {M(free[0])}-{M(free[1])}: {have} outlets, needs {needed}");
                }
        }

        private void TwoWay(ElecRoom room)
        {
            var stair = Elec.Named(room.Name, "stair", "מדרגות");
            var corridor = Elec.Named(room.Name, "corridor", "hall", "מסדרון") && room.Boundary.Count > 0
                && Math.Max(room.Boundary.Max(p => p.X) - room.Boundary.Min(p => p.X),
                    room.Boundary.Max(p => p.Y) - room.Boundary.Min(p => p.Y)) > Revit.Feet(3);
            if (!stair && !corridor) return;

            var switches = Scene.Devices.Where(d => Elec.Kind(d) == "switch").ToList();
            var lights = room.Devices.Where(d => Elec.Kind(d) == "light").ToList();
            var single = lights.Where(l =>
                Elec.SwitchId(l) == null || switches.Count(s => Elec.SwitchId(s) == Elec.SwitchId(l)) < 2).ToList();
            foreach (var light in single) Add("two_way", room, light, "needs switching from both ends");
            if (lights.Count == 0 && room.Devices.Count(d => Elec.Kind(d) == "switch") < 2)
                Add("two_way", room, null, "needs switches at both ends");
        }

        private void Feeds(ElecRoom room)
        {
            var appliances = room.Items.Where(NeedsFeed).ToList();
            var feeds = room.Devices.Count(d => Elec.Kind(d) == "outlet" && IsDedicated(d));
            if (feeds < appliances.Count)
                Add("dedicated", room, null,
                    $"{appliances.Count} appliances ({string.Join(",", appliances.Select(a => a.Id))}), {feeds} dedicated outlets");
        }

        private void LightCentre(ElecRoom room)
        {
            if (!room.HasWardrobe) return;
            var ceiling = room.Devices.Where(d => Elec.Kind(d) == "light" && ElecData.Get(d, "Use") == null
                && ((LocationPoint)d.Location).Point.Z - room.Z > Revit.Feet(1.8)).ToList();
            if (ceiling.Count != 1) return;
            var off = Elec.Flat(((LocationPoint)ceiling[0].Location).Point).DistanceTo(Elec.Flat(room.LightPoint()));
            if (off > Revit.Feet(0.3))
                Add("light_center", room, ceiling[0], $"{M(off)} m from the centre of the ceiling clear of wardrobes");
        }

        private void Panel(ElecRoom room, FamilyInstance panel, XYZ point, ElecSegment segment)
        {
            if (segment == null) return;
            if (segment.Wall?.Location is LocationCurve line)
            {
                var z = line.Curve.GetEndPoint(0).Z;
                var reach = segment.Wall.Width / 2 + Revit.Feet(0.15);
                var bed = Scene.Furnishings.FirstOrDefault(i => i.IsBed && Math.Abs(i.Min.Z - room.Z) < Revit.Feet(1)
                    && new[] { i.Min, i.Max, new XYZ(i.Min.X, i.Max.Y, 0), new XYZ(i.Max.X, i.Min.Y, 0) }
                        .Any(c => line.Curve.Distance(Elec.Flat(c, z)) < reach));
                if (bed != null) Add("panel", room, panel, $"on a wall shared with bed {bed.Id}");
            }
            var blocker = room.Items.FirstOrDefault(i => i.Min.Z - room.Z < Revit.Feet(2)
                && new[] { 0.2, 0.4, 0.6, 0.8 }.Any(d => i.Distance(point + segment.Inward * Revit.Feet(d)) < 0.001));
            if (blocker != null) Add("panel", room, panel, $"less than 0.8 m clear in front: {blocker.Id}");
        }

        public void Circuits(List<ElecRoom> rooms, bool wholeProject)
        {
            var circuits = rooms.SelectMany(r => r.Devices).Select(Elec.Circuit).Where(c => c != null)
                .GroupBy(c => Elec.Num(c.Id)).OrderBy(g => g.Key).Select(g => g.First()).ToList();
            var lighting = 0;
            var heavy = new List<ElectricalSystem>();

            foreach (var circuit in circuits)
            {
                var members = circuit.Elements.Cast<Element>().ToList();
                var outlets = members.Where(e => Elec.Kind(e) == "outlet").ToList();
                var general = outlets.Count(o => !IsDedicated(o));
                var dedicated = outlets.Any(IsDedicated);
                var lights = members.Any(e => Elec.Kind(e) == "light");
                if (lights) lighting++;
                if (dedicated) heavy.Add(circuit);

                if (general > 8) Add("circuit", null, circuit, $"{general} outlets (max 8)");
                if (dedicated && members.Count > 1) Add("dedicated", null, circuit, "a dedicated feed shares its circuit");

                var rating = circuit.get_Parameter(BuiltInParameter.RBS_ELEC_CIRCUIT_RATING_PARAM)?.AsDouble() ?? 0;
                var expected = dedicated ? 0 : general > 0 ? 16 : lights ? 10 : 0;
                if (expected > 0 && Math.Abs(rating - expected) > 0.01)
                    Add("breaker", null, circuit, $"{rating:0.#} A, expected {expected} A");
            }

            if (!wholeProject) return;
            if (lighting == 1) Add("circuit", null, null, "all lighting is on one circuit (use 2-3)");

            foreach (var circuit in heavy.Where(c => ElecData.Get(c, "Phase") == null))
                Add("phase", null, circuit, "no phase set");
            var phases = new[] { "L1", "L2", "L3" }
                .Select(p => heavy.Count(c => ElecData.Get(c, "Phase") == p)).ToList();
            if (phases.Max() - phases.Min() > 1)
                Add("phase", null, null, $"dedicated circuits per phase L1/L2/L3: {string.Join("/", phases)}");
        }
    }
}
