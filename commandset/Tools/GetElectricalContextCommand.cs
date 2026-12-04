using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RevitMCPCommandSet.Tools
{
    public class GetElectricalContextCommand : ToolCommand
    {
        public GetElectricalContextCommand(UIApplication uiApp) : base(uiApp) { }

        public override string CommandName => "get_electrical_context";

        protected override object Run(UIApplication app, Document doc, JObject args)
        {
            var scene = new ElecScene(doc);
            // Without rooms: an index to choose from.
            if (!(args["rooms"] is JArray names) || names.Count == 0)
                return new JObject
                {
                    ["total"] = scene.Rooms.Count,
                    ["rooms"] = new JArray(scene.Rooms.Select(r => new JObject
                    {
                        ["id"] = Elec.Num(r.Id), ["number"] = r.Number, ["name"] = ElecRoom.NameOf(r), ["level"] = r.Level.Name
                    }))
                };

            var rooms = scene.Select(names);
            var result = new JObject { ["rooms"] = new JArray(rooms.Select(Describe)) };
            var circuits = rooms.SelectMany(r => r.Devices).Select(Elec.Circuit).Where(c => c != null)
                .GroupBy(c => Elec.Num(c.Id)).OrderBy(g => g.Key).Select(g => Describe(g.First()));
            Elec.Put(result, "circuits", new JArray(circuits));
            return result;
        }

        private static JObject Describe(ElecRoom room)
        {
            var light = room.LightPoint();
            var result = new JObject
            {
                ["id"] = Elec.Num(room.Room.Id),
                ["name"] = room.Name,
                ["level"] = room.Room.Level.Name,
                ["z"] = Revit.Metres(room.Z),
                ["ceiling"] = Revit.Metres(room.CeilingHeight(light)),
                ["light_at"] = Elec.Xy(light),
                ["boundary"] = new JArray(room.Boundary.Select(Elec.Xy))
            };

            Elec.Put(result, "walls", new JArray(room.Segments.Select(s =>
            {
                var o = new JObject { ["seg"] = s.N };
                if (s.Wall != null) o["wall"] = Elec.Num(s.Wall.Id);
                o["from"] = Elec.Xy(s.From);
                o["to"] = Elec.Xy(s.To);
                o["len"] = Revit.Metres(s.Length);
                Elec.Put(o, "free", new JArray(room.Free(s).Select(f => Elec.Range(f[0], f[1]))));
                return o;
            })));

            Elec.Put(result, "doors", new JArray(room.Doors.Select(d =>
            {
                var o = Describe(d);
                if (d.Latch != null)
                {
                    o["latch"] = Revit.Metres(d.Latch.Value);
                    o["swing"] = d.SwingsIn ? "in" : "out";
                }
                return o;
            })));
            Elec.Put(result, "windows", new JArray(room.Windows.Select(w =>
            {
                var o = Describe(w);
                o["sill"] = Revit.Metres(w.Sill);
                return o;
            })));

            Elec.Put(result, "furniture", new JArray(room.Items.Where(i => i.Wet == null).Select(i => Describe(room, i))));
            Elec.Put(result, "wet", new JArray(room.Items.Where(i => i.Wet != null).Select(i =>
            {
                var o = Describe(room, i);
                o["wet"] = i.Wet;
                return o;
            })));
            Elec.Put(result, "devices", new JArray(room.Devices.Select(d => Describe(room, d))));
            return result;
        }

        private static JObject Describe(ElecOpening opening) => new JObject
        {
            ["id"] = opening.Item.Id,
            ["seg"] = opening.Segment.N,
            ["span"] = Elec.Range(opening.A, opening.B)
        };

        private static JObject Describe(ElecRoom room, ElecItem item) => new JObject
        {
            ["id"] = item.Id,
            ["name"] = item.Name,
            ["box"] = new JArray(item.Box.Select(Revit.Metres)),
            ["h"] = Elec.Range(item.Min.Z - room.Z, item.Max.Z - room.Z)
        };

        private static JObject Describe(ElecRoom room, FamilyInstance device)
        {
            var p = ((LocationPoint)device.Location).Point;
            var o = new JObject { ["id"] = Elec.Num(device.Id) };
            Elec.Put(o, "key", Revit.GetKey(device));
            o["kind"] = Elec.Kind(device);
            o["type"] = Elec.TypeName(device);
            var segment = Elec.Kind(device) == "light" ? null : room.SegmentAt(p);
            if (segment != null)
            {
                o["seg"] = segment.N;
                o["offset"] = Revit.Metres(segment.Along(p));
            }
            else o["at"] = Elec.Xy(p);
            o["height"] = Revit.Metres(p.Z - room.Z);
            Elec.Put(o, "use", ElecData.Get(device, "Use"));
            Elec.Put(o, "ip", ElecData.Get(device, "Ip"));
            Elec.Put(o, "switch_id", Elec.SwitchId(device));
            var circuit = Elec.Circuit(device);
            if (circuit != null) o["circuit"] = Elec.CircuitLabel(circuit);
            return o;
        }

        private static JObject Describe(ElectricalSystem circuit)
        {
            var o = new JObject { ["id"] = Elec.CircuitLabel(circuit) };
            var panel = circuit.BaseEquipment;
            if (panel != null) o["panel"] = Revit.GetKey(panel) ?? panel.Name;
            var rating = circuit.get_Parameter(BuiltInParameter.RBS_ELEC_CIRCUIT_RATING_PARAM)?.AsDouble();
            Elec.Put(o, "breaker_a", rating);
            Elec.Put(o, "phase", ElecData.Get(circuit, "Phase"));
            o["devices"] = circuit.Elements?.Size ?? 0;
            return o;
        }
    }
}
