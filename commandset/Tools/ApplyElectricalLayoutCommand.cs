using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RevitMCPCommandSet.Tools
{
    public class ApplyElectricalLayoutCommand : ToolCommand
    {
        public ApplyElectricalLayoutCommand(UIApplication uiApp) : base(uiApp) { }

        public override string CommandName => "apply_electrical_layout";

        protected override object Run(UIApplication app, Document doc, JObject args)
        {
            var scene = new ElecScene(doc);
            // Order matters: links and circuits refer to the devices.
            var items = new List<JObject>();
            foreach (var key in args["delete"] as JArray ?? new JArray())
                items.Add(new JObject { ["op"] = "delete", ["key"] = key });
            Queue(items, args, "devices", i => (string)i["key"]);
            Queue(items, args, "links", i => (string)i["switches"]?.First);
            Queue(items, args, "circuits", i => (string)i["id"]);

            return Batch.Run(doc, "Electrical layout", args, items, (item, changes) =>
            {
                switch ((string)item["op"])
                {
                    case "delete":
                        var found = Revit.FindByKey(doc, (string)item["key"]);
                        if (found == null) return;
                        changes.Deleted.Add(Elec.Num(found.Id));
                        doc.Delete(found.Id);
                        break;
                    case "devices": Device(scene, item, changes); break;
                    case "links": Link(doc, item, changes); break;
                    case "circuits": Circuit(doc, item, changes); break;
                }
            });
        }

        private static void Queue(List<JObject> items, JObject args, string field, Func<JToken, string> key)
        {
            foreach (var source in args[field] as JArray ?? new JArray())
            {
                var item = (JObject)source.DeepClone();
                item["op"] = field;
                item["key"] = key(source);
                items.Add(item);
            }
        }

        // ---- devices ----

        private sealed class Spot
        {
            public ElecRoom Room;
            public ElecSegment Segment; // null: on the ceiling or free at a point
            public XYZ Point;
        }

        private static void Device(ElecScene scene, JObject item, Changes changes)
        {
            var doc = scene.Doc;
            var key = (string)item["key"] ?? throw new ArgumentException("A device needs a key.");
            var existing = Revit.FindByKey(doc, key) as FamilyInstance;
            var changed = false;

            if (existing == null && item["id"] != null) // adopt an unkeyed element
            {
                existing = Revit.Get(doc, (long)item["id"]) as FamilyInstance
                           ?? throw new ArgumentException("id is not a family instance.");
                Revit.SetKey(existing, key);
                changed = true;
            }

            var typeName = (string)item["type"];
            var symbol = typeName == null ? existing?.Symbol : Revit.FindType(doc, typeName) as FamilySymbol;
            if (symbol == null) throw new ArgumentException("A new device needs a family type.");
            if (Elec.Kind(symbol) == null) throw new ArgumentException($"'{typeName}' is not an electrical type.");

            var spot = Target(scene, item, existing, Elec.Kind(symbol));
            var device = existing;
            if (existing == null)
            {
                if (spot == null) throw new ArgumentException("A new device needs a room.");
                device = Place(doc, symbol, spot);
                Revit.SetKey(device, key);
                changes.Created.Add(Elec.Num(device.Id));
            }
            else
            {
                if (device.Symbol.Id != symbol.Id)
                {
                    device.ChangeTypeId(symbol.Id);
                    changed = true;
                }
                if (spot != null && NeedsNewHost(device, spot))
                {
                    device = Rehost(doc, device, symbol, spot);
                    changes.Deleted.Add(Elec.Num(existing.Id));
                    changes.Created.Add(Elec.Num(device.Id));
                    doc.Delete(existing.Id);
                    changed = false;
                }
                else if (spot != null) changed |= MoveTo(doc, device, spot);
            }

            changed |= ElecData.Set(device, "Use", (string)item["use"]);
            changed |= ElecData.Set(device, "Ip", (string)item["ip"]);
            if (item["distribution_system"] != null) changed |= SetDistribution(doc, device, (string)item["distribution_system"]);

            if (changes.Created.Count > 0) return;
            (changed ? changes.Changed : changes.Skipped).Add(Elec.Num(device.Id));
        }

        /// <summary>Where the item asks the device to be; null to leave it.</summary>
        private static Spot Target(ElecScene scene, JObject item, FamilyInstance existing, string kind)
        {
            var height = (double?)item["height"];
            var roomName = (string)item["room"];
            var placed = item["seg"] != null || item["at"] != null;
            if (item["offset"] != null && item["seg"] == null) throw new ArgumentException("offset needs seg.");

            // An existing device moves in plan only when seg or at is given.
            if (existing != null && !placed)
            {
                if (height == null) return null;
                var current = ((LocationPoint)existing.Location).Point;
                var level = scene.Doc.GetElement(existing.LevelId) as Level
                            ?? (roomName != null ? scene.Find(roomName).Room.Level : null)
                            ?? throw new ArgumentException("Give the room to change the height.");
                return new Spot { Point = Elec.Flat(current, level.ProjectElevation + Revit.Feet(height.Value)) };
            }
            if (roomName == null) throw new ArgumentException("A position needs a room.");
            if (!placed && kind != "light") throw new ArgumentException("Give seg or at.");

            var room = scene.Find(roomName);
            if (item["seg"] != null)
            {
                var n = (int)item["seg"];
                if (n < 0 || n >= room.Segments.Count) throw new ArgumentException($"No wall segment {n}.");
                var segment = room.Segments[n];
                var offset = Revit.Feet((double?)item["offset"] ?? throw new ArgumentException("A wall device needs offset."));
                if (offset < 0 || offset > segment.Length)
                    throw new ArgumentException($"offset is outside the segment (0-{Revit.Metres(segment.Length)}).");
                if (height == null) throw new ArgumentException("A wall device needs height.");
                return new Spot { Room = room, Segment = segment, Point = segment.At(offset, room.Z + Revit.Feet(height.Value)) };
            }

            var xy = item["at"] != null ? Revit.Point(item["at"]) : room.LightPoint();
            var z = height != null ? Revit.Feet(height.Value) : room.CeilingHeight(xy);
            return new Spot { Room = room, Point = Elec.Flat(xy, room.Z + z) };
        }

        private static FamilyInstance Place(Document doc, FamilySymbol symbol, Spot spot)
        {
            if (!symbol.IsActive) symbol.Activate();
            var level = spot.Room.Room.Level;
            var segment = spot.Segment;
            var placement = symbol.Family.FamilyPlacementType;
            FamilyInstance device;

            if (placement == FamilyPlacementType.WorkPlaneBased)
            {
                var face = segment != null ? SideFace(segment) : CeilingFace(spot);
                var direction = segment != null ? XYZ.BasisZ.CrossProduct(segment.Inward) : XYZ.BasisX;
                var plane = (PlanarFace)doc.GetElement(face).GetGeometryObjectFromReference(face);
                var onFace = spot.Point - plane.FaceNormal * (spot.Point - plane.Origin).DotProduct(plane.FaceNormal);
                device = doc.Create.NewFamilyInstance(face, onFace, direction, symbol);
            }
            else if (placement == FamilyPlacementType.OneLevelBasedHosted)
            {
                var host = segment != null
                    ? segment.Wall ?? throw new ArgumentException("The segment is not a wall.")
                    : (Element)(spot.Room.CeilingAt(spot.Point) ?? throw new ArgumentException("No ceiling to host on."));
                device = doc.Create.NewFamilyInstance(spot.Point, symbol, host, level, StructuralType.NonStructural);
            }
            else
            {
                device = doc.Create.NewFamilyInstance(spot.Point, symbol, level, StructuralType.NonStructural);
            }

            doc.Regenerate();
            MoveTo(doc, device, spot);
            return device;
        }

        private static Reference SideFace(ElecSegment segment)
        {
            var wall = segment.Wall ?? throw new ArgumentException("The segment is not a wall.");
            foreach (var side in new[] { ShellLayerType.Interior, ShellLayerType.Exterior })
                foreach (var reference in HostObjectUtils.GetSideFaces(wall, side))
                    if (wall.GetGeometryObjectFromReference(reference) is PlanarFace face
                        && face.FaceNormal.DotProduct(segment.Inward) > 0.9)
                        return reference;
            throw new ArgumentException("No wall face on the room side.");
        }

        private static Reference CeilingFace(Spot spot)
        {
            var ceiling = spot.Room.CeilingAt(spot.Point) ?? throw new ArgumentException("No ceiling to host on.");
            return HostObjectUtils.GetBottomFaces(ceiling).First();
        }

        private static bool NeedsNewHost(FamilyInstance device, Spot spot)
        {
            if (device.Host == null || device.Host is Level || spot.Room == null) return false;
            if (spot.Segment == null) return device.Host is Wall;
            return device.Host.Id != spot.Segment.Wall?.Id
                   || device.HostFace != null && Elec.Facing(device).DotProduct(spot.Segment.Inward) < 0;
        }

        // A hosted instance cannot change host: place a copy that keeps its data, link and circuit.
        private static FamilyInstance Rehost(Document doc, FamilyInstance old, FamilySymbol symbol, Spot spot)
        {
            var device = Place(doc, symbol, spot);
            Revit.SetKey(device, Revit.GetKey(old));
            ElecData.Set(device, "Use", ElecData.Get(old, "Use"));
            ElecData.Set(device, "Ip", ElecData.Get(old, "Ip"));
            var switchId = Elec.SwitchId(old);
            if (switchId != null) device.get_Parameter(BuiltInParameter.RBS_ELEC_SWITCH_ID_PARAM)?.Set(switchId);
            if (old.MEPModel?.GetElectricalSystems()?.Count > 0)
            {
                if (Elec.Kind(old) == "panel")
                    throw new ArgumentException("This panel feeds or has circuits: move it to another wall in Revit.");
                var circuit = Elec.Circuit(old);
                if (circuit != null && !circuit.AddToCircuit(Set(device)))
                    throw new InvalidOperationException("Could not keep the circuit.");
            }
            return device;
        }

        private static bool MoveTo(Document doc, FamilyInstance device, Spot spot)
        {
            var moved = false;
            var hosted = device.HostFace != null || device.Host != null && !(device.Host is Level);
            var inward = spot.Segment?.Inward;

            if (inward != null && device.HostFace == null)
            {
                if (!hosted)
                {
                    // A free-standing family on a wall: turn it into the room.
                    var angle = Elec.Flat(device.FacingOrientation).AngleOnPlaneTo(inward, XYZ.BasisZ);
                    if (angle > 0.001 && angle < 2 * Math.PI - 0.001)
                    {
                        var origin = ((LocationPoint)device.Location).Point;
                        ElementTransformUtils.RotateElement(doc, device.Id, Line.CreateBound(origin, origin + XYZ.BasisZ), angle);
                        moved = true;
                    }
                }
                else if (device.FacingOrientation.DotProduct(inward) < 0 && device.CanFlipFacing)
                {
                    device.flipFacing();
                    moved = true;
                }
            }

            var delta = spot.Point - ((LocationPoint)device.Location).Point;
            // A hosted device stays on its host's surface.
            if (hosted && inward != null) delta -= inward * delta.DotProduct(inward);
            else if (hosted && spot.Room != null) delta = Elec.Flat(delta);
            if (delta.GetLength() > Revit.Feet(0.002))
            {
                ElementTransformUtils.MoveElement(doc, device.Id, delta);
                moved = true;
            }
            return moved;
        }

        private static bool SetDistribution(Document doc, FamilyInstance panel, string name)
        {
            var type = new FilteredElementCollector(doc).OfClass(typeof(DistributionSysType))
                .FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"No distribution system '{name}'.");
            var parameter = panel.get_Parameter(BuiltInParameter.RBS_FAMILY_CONTENT_DISTRIBUTION_SYSTEM)
                            ?? throw new ArgumentException("The device takes no distribution system.");
            if (parameter.AsElementId() == type.Id) return false;
            if (!parameter.Set(type.Id)) throw new ArgumentException($"The panel rejected '{name}'.");
            return true;
        }

        // ---- switch links: Switch ID is the first switch's key ----

        private static FamilyInstance ByKey(Document doc, string key) =>
            Revit.FindByKey(doc, key) as FamilyInstance ?? throw new ArgumentException($"No device '{key}'.");

        private static void Link(Document doc, JObject item, Changes changes)
        {
            doc.Regenerate();
            var id = (string)item["key"] ?? throw new ArgumentException("A link needs switches.");
            var members = item["switches"].Concat(item["lights"] as JArray ?? new JArray())
                .Select(k => ByKey(doc, (string)k)).ToList();
            var wanted = new HashSet<ElementId>(members.Select(m => m.Id));

            // The list is complete: others carrying this id are unlinked.
            var stale = new FilteredElementCollector(doc)
                .WherePasses(new ElementMulticategoryFilter(new[]
                    { BuiltInCategory.OST_LightingDevices, BuiltInCategory.OST_LightingFixtures }))
                .WhereElementIsNotElementType()
                .Where(e => !wanted.Contains(e.Id) && Elec.SwitchId(e) == id).ToList();

            foreach (var element in members.Cast<Element>().Concat(stale))
            {
                var value = wanted.Contains(element.Id) ? id : "";
                var parameter = element.get_Parameter(BuiltInParameter.RBS_ELEC_SWITCH_ID_PARAM)
                                ?? throw new ArgumentException($"{element.Id} has no Switch ID.");
                if ((parameter.AsString() ?? "") == value) continue;
                parameter.Set(value);
                changes.Changed.Add(Elec.Num(element.Id));
            }
        }

        // ---- circuits ----

        private static ElementSet Set(Element element)
        {
            var set = new ElementSet();
            set.Insert(element);
            return set;
        }

        private static void Circuit(Document doc, JObject item, Changes changes)
        {
            doc.Regenerate();
            var key = Elec.CircuitPrefix + ((string)item["id"] ?? throw new ArgumentException("A circuit needs an id."));
            var system = Revit.FindByKey(doc, key) as ElectricalSystem;
            var changed = false;
            var created = false;

            if (item["devices"] is JArray keys)
            {
                var devices = keys.Select(k => ByKey(doc, (string)k)).ToList();
                if (devices.Count == 0) throw new ArgumentException("devices is empty.");

                foreach (var device in devices)
                {
                    var other = Elec.Circuit(device);
                    if (other == null || other.Id == system?.Id) continue;
                    if (other.Elements.Size <= 1) doc.Delete(other.Id);
                    else other.RemoveFromCircuit(Set(device));
                    changed = true;
                }

                if (system == null)
                {
                    system = ElectricalSystem.Create(doc, devices.Select(d => d.Id).ToList(), ElectricalSystemType.PowerCircuit)
                             ?? throw new InvalidOperationException("Revit did not create the circuit.");
                    Revit.SetKey(system, key);
                    system.get_Parameter(BuiltInParameter.RBS_ELEC_CIRCUIT_NAME)?.Set((string)item["id"]);
                    changes.Created.Add(Elec.Num(system.Id));
                    created = true;
                }
                else
                {
                    var current = system.Elements.Cast<Element>().ToList();
                    foreach (var device in devices.Where(d => current.All(c => c.Id != d.Id)))
                    {
                        if (!system.AddToCircuit(Set(device)))
                            throw new InvalidOperationException($"Could not add {Revit.GetKey(device)}.");
                        changed = true;
                    }
                    foreach (var extra in current.Where(c => devices.All(d => d.Id != c.Id)))
                    {
                        system.RemoveFromCircuit(Set(extra));
                        changed = true;
                    }
                }
            }
            if (system == null) throw new ArgumentException("A new circuit needs devices.");

            var panelKey = (string)item["panel"];
            if (panelKey != null)
            {
                var panel = ByKey(doc, panelKey);
                if (system.BaseEquipment?.Id != panel.Id)
                {
                    system.SelectPanel(panel);
                    changed = true;
                }
            }
            var breaker = (double?)item["breaker_a"];
            if (breaker != null)
            {
                var rating = system.get_Parameter(BuiltInParameter.RBS_ELEC_CIRCUIT_RATING_PARAM);
                if (Math.Abs(rating.AsDouble() - breaker.Value) > 0.01)
                {
                    rating.Set(breaker.Value);
                    changed = true;
                }
            }
            changed |= ElecData.Set(system, "Phase", (string)item["phase"]);

            if (!created) (changed ? changes.Changed : changes.Skipped).Add(Elec.Num(system.Id));
        }
    }
}
