using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Tools
{
    /// <summary>Places or updates point-based family instances, matched by their key.</summary>
    public sealed class PlaceInstancesBatchCommand : ToolCommand
    {
        public PlaceInstancesBatchCommand(UIApplication uiApp) : base(uiApp) { }

        public override string CommandName => "place_instances_batch";

        protected override object Run(UIApplication app, Document doc, JObject args)
        {
            var items = args["items"] as JArray ?? throw new ArgumentException("'items' is required.");
            return Batch.Run(doc, "MCP place instances", args, items,
                (item, changes) => PlaceInstance.Apply(doc, item, changes));
        }
    }

    internal static class PlaceInstance
    {
        private const double Tolerance = 0.003; // feet, about 1 mm

        public static void Apply(Document doc, JObject item, Changes changes)
        {
            var key = (string)item["key"];
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("'key' is required.");

            var found = Revit.FindByKey(doc, key);
            var instance = found as FamilyInstance;
            if (found != null && instance == null)
                throw new ArgumentException($"Key belongs to element {found.Id.GetValue()}, not a family instance.");

            var typeName = (string)item["type"];
            var symbol = typeName != null ? FindSymbol(doc, typeName)
                : instance?.Symbol ?? throw new ArgumentException("'type' is required for a new instance.");
            var level = item["level"] != null ? Revit.FindLevel(doc, (string)item["level"]) : null;
            var host = item["host"] != null ? Revit.Get(doc, (long)item["host"]) : null;
            var point = item["point"] != null ? Revit.Point(item["point"]) : null;
            var hasZ = (item["point"] as JArray)?.Count > 2;

            var changed = false;
            long? replaced = null;
            if (instance != null)
            {
                var rehost = host != null && instance.Host?.Id != host.Id;
                var relevel = level != null && instance.LevelId != ElementId.InvalidElementId
                              && instance.LevelId != level.Id;
                if (relevel && !rehost)
                {
                    var parameter = instance.get_Parameter(BuiltInParameter.FAMILY_LEVEL_PARAM);
                    if (parameter != null && !parameter.IsReadOnly) changed = parameter.Set(level.Id);
                    relevel = !changed;
                }
                if (rehost || relevel)
                {
                    if (point == null)
                        throw new ArgumentException("'point' is required to move to another host or level.");
                    replaced = instance.Id.GetValue();
                    doc.Delete(instance.Id);
                    changes.Deleted.Add(replaced.Value);
                    instance = null;
                }
            }

            var isNew = instance == null;
            if (isNew)
            {
                if (point == null) throw new ArgumentException("'point' is required for a new instance.");
                instance = Create(doc, symbol, point, hasZ, level, host, out point);
                hasZ = true;
                Revit.SetKey(instance, key);
                changes.Created.Add(instance.Id.GetValue());
            }
            else if (instance.GetTypeId() != symbol.Id)
            {
                instance.Symbol = symbol;
                changed = true;
            }
            doc.Regenerate();

            if (point != null)
            {
                if (!hasZ) point = new XYZ(point.X, point.Y, Location(instance).Z);
                changed |= Move(doc, instance, point);
            }
            if (item["rotation"] != null) changed |= Rotate(doc, instance, (double)item["rotation"]);

            // Parameters last, so that an explicit offset or sill height wins over the point's z.
            if (item["params"] is JObject values)
                foreach (var value in values)
                {
                    Revit.SetParameter(instance, value.Key, value.Value);
                    changed = true;
                }

            if (!isNew) (changed ? changes.Changed : changes.Skipped).Add(instance.Id.GetValue());
        }

        private static FamilySymbol FindSymbol(Document doc, string name) =>
            Revit.FindType(doc, name) as FamilySymbol
            ?? throw new ArgumentException($"'{name}' is not a loadable family type.");

        private static FamilyInstance Create(Document doc, FamilySymbol symbol, XYZ point, bool hasZ,
            Level level, Element host, out XYZ placed)
        {
            var placement = symbol.Family.FamilyPlacementType;
            if (placement == FamilyPlacementType.OneLevelBasedHosted && level == null && host != null)
                level = doc.GetElement(host.LevelId) as Level;
            if (!hasZ)
            {
                if (level == null) throw new ArgumentException("Give 'level' or a point with z.");
                point = new XYZ(point.X, point.Y, level.ProjectElevation);
            }
            placed = point;
            doc.Regenerate(); // a newly activated type must be regenerated before use

            switch (placement)
            {
                case FamilyPlacementType.OneLevelBased:
                    if (host != null) throw new ArgumentException("This family is not hosted: omit 'host'.");
                    return doc.Create.NewFamilyInstance(point, symbol, Required(level), StructuralType.NonStructural);

                case FamilyPlacementType.OneLevelBasedHosted:
                    if (host == null) throw new ArgumentException("This family needs a 'host' element.");
                    return doc.Create.NewFamilyInstance(point, symbol, host, Required(level),
                        StructuralType.NonStructural);

                case FamilyPlacementType.WorkPlaneBased:
                    if (host == null)
                        return doc.Create.NewFamilyInstance(Required(level).GetPlaneReference(), point,
                            XYZ.BasisX, symbol);
                    var (face, onFace) = NearestFace(host, point);
                    placed = onFace;
                    return doc.Create.NewFamilyInstance(face.Reference, onFace,
                        ZeroDirection(face.FaceNormal), symbol);

                default:
                    throw new ArgumentException($"Placement type {placement} is not supported.");
            }
        }

        private static Level Required(Level level) =>
            level ?? throw new ArgumentException("'level' is required.");

        private static (PlanarFace, XYZ) NearestFace(Element host, XYZ point)
        {
            var geometry = host.get_Geometry(new Options { ComputeReferences = true })
                           ?? throw new ArgumentException("The host has no geometry.");
            var nearest = geometry.OfType<Solid>()
                .SelectMany(solid => solid.Faces.Cast<Face>())
                .OfType<PlanarFace>()
                .Select(face => new { face, hit = face.Project(point) })
                .Where(x => x.hit != null)
                .OrderBy(x => x.hit.Distance)
                .FirstOrDefault()
                ?? throw new ArgumentException("No planar face of the host is next to the point.");
            return (nearest.face, nearest.hit.XYZPoint);
        }

        // Direction of 0 degrees on a face: world X on horizontal faces; on walls, so that the family is upright.
        private static XYZ ZeroDirection(XYZ normal) =>
            Math.Abs(normal.Z) > 0.99 ? XYZ.BasisX : XYZ.BasisZ.CrossProduct(normal).Normalize();

        private static XYZ Location(FamilyInstance instance) =>
            (instance.Location as LocationPoint)?.Point
            ?? throw new ArgumentException("The instance has no location point.");

        // The direction in which a hosted instance cannot move.
        private static XYZ FixedAxis(FamilyInstance instance)
        {
            switch (instance.Symbol.Family.FamilyPlacementType)
            {
                case FamilyPlacementType.OneLevelBasedHosted:
                    return instance.Host is Wall ? instance.FacingOrientation : XYZ.BasisZ;
                case FamilyPlacementType.WorkPlaneBased:
                    return instance.Host == null || instance.Host is Level ? null : instance.GetTransform().BasisZ;
                default:
                    return null;
            }
        }

        private static bool Move(Document doc, FamilyInstance instance, XYZ target)
        {
            var start = Location(instance);
            var delta = target - start;
            var axis = FixedAxis(instance);
            if (axis != null) delta -= axis * delta.DotProduct(axis);
            if (delta.GetLength() < Tolerance) return false;

            ElementTransformUtils.MoveElement(doc, instance.Id, delta);
            doc.Regenerate();
            var actual = Location(instance);
            if (actual.DistanceTo(start + delta) > Tolerance)
                throw new InvalidOperationException(
                    $"Revit put it at {Revit.Json(actual).ToString(Newtonsoft.Json.Formatting.None)} instead.");
            return true;
        }

        // Absolute angle, counter-clockwise about the instance's up axis (the face normal when face-based).
        private static bool Rotate(Document doc, FamilyInstance instance, double degrees)
        {
            if (instance.Symbol.Family.FamilyPlacementType == FamilyPlacementType.OneLevelBasedHosted)
                throw new ArgumentException("A hosted instance follows its host: omit 'rotation'.");

            var transform = instance.GetTransform();
            var axis = transform.BasisZ;
            var current = ZeroDirection(axis).AngleOnPlaneTo(transform.BasisX, axis);
            var delta = Math.IEEERemainder(degrees * Math.PI / 180 - current, 2 * Math.PI);
            if (Math.Abs(delta) < 1e-4) return false;

            var origin = Location(instance);
            ElementTransformUtils.RotateElement(doc, instance.Id, Line.CreateBound(origin, origin + axis), delta);
            doc.Regenerate();
            return true;
        }
    }
}
