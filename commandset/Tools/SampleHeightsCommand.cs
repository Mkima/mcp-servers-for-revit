using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Tools
{
    /// <summary>Casts a ray down at each point and reports the first element hit.</summary>
    public class SampleHeightsCommand : ToolCommand
    {
        private const int MaxPoints = 2500;

        public SampleHeightsCommand(UIApplication uiApp) : base(uiApp) { }

        public override string CommandName => "sample_heights";

        private sealed class Sample
        {
            public double X, Y;
            public double? Z;
            public Element Element;
            public bool Gap;
        }

        protected override object Run(UIApplication app, Document doc, JObject args)
        {
            var columns = 0;
            var samples = Points(args, ref columns);
            if (samples.Count > MaxPoints)
                throw new ArgumentException($"{samples.Count} points: the maximum is {MaxPoints}.");

            Raycast(doc, args, samples);
            FindGaps(args, samples, columns);

            var limit = (int?)args["limit"] ?? 50;
            var shown = samples.Take(limit).ToList();
            var gaps = samples.Where(s => s.Gap).ToList();

            var result = new JObject { ["total"] = samples.Count };
            var heights = samples.Where(s => s.Z != null).Select(s => s.Z.Value).ToList();
            if (heights.Count > 0) result["z_range"] = new JArray(heights.Min(), heights.Max());
            result["gap_total"] = gaps.Count;
            if (gaps.Count > 0) result["gaps"] = new JArray(gaps.Take(limit).Select(Row));
            result["points"] = new JArray(shown.Select(Row));

            var names = new JObject();
            foreach (var element in shown.Concat(gaps.Take(limit)).Where(s => s.Element != null)
                         .Select(s => s.Element).GroupBy(e => e.Id.GetValue()).OrderBy(g => g.Key)
                         .Select(g => g.First()))
                names[element.Id.GetValue().ToString()] = $"{element.Category?.Name}: {element.Name}";
            result["elements"] = names;
            return result;
        }

        // [x, y, z, id], or [x, y] where nothing was hit.
        private static JArray Row(Sample s) => s.Z == null
            ? new JArray(s.X, s.Y)
            : new JArray(s.X, s.Y, s.Z, s.Element.Id.GetValue());

        private static List<Sample> Points(JObject args, ref int columns)
        {
            if (args["points"] is JArray points)
                return points.Select(p => new Sample { X = (double)p[0], Y = (double)p[1] }).ToList();

            var bbox = args["bbox"] as JArray ?? throw new ArgumentException("Give points, or bbox and step.");
            var step = (double?)args["step"] ?? 0.5;
            if (step <= 0) throw new ArgumentException("step must be positive.");
            double x0 = (double)bbox[0], y0 = (double)bbox[1];
            columns = (int)Math.Floor(((double)bbox[2] - x0) / step + 1e-6) + 1;
            var rows = (int)Math.Floor(((double)bbox[3] - y0) / step + 1e-6) + 1;
            if (columns < 1 || rows < 1 || (long)columns * rows > MaxPoints)
                throw new ArgumentException($"The grid must have 1 to {MaxPoints} points.");

            var grid = new List<Sample>();
            for (var j = 0; j < rows; j++)
                for (var i = 0; i < columns; i++)
                    grid.Add(new Sample { X = Math.Round(x0 + i * step, 3), Y = Math.Round(y0 + j * step, 3) });
            return grid;
        }

        private static void Raycast(Document doc, JObject args, List<Sample> samples)
        {
            var categories = args["categories"]?.Values<string>().ToList();
            var from = Revit.Feet((double?)args["from_z"] ?? 1000);

            // Rays need a 3D view: a temporary one without crop, template or hidden elements, rolled back.
            using (var transaction = new Transaction(doc, "Sample heights"))
            {
                transaction.Start();
                var viewType = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>().First(t => t.ViewFamily == ViewFamily.ThreeDimensional);
                var view = View3D.CreateIsometric(doc, viewType.Id);
                view.ViewTemplateId = ElementId.InvalidElementId;
                view.DetailLevel = ViewDetailLevel.Fine;
                doc.Regenerate();

                var intersector = new ReferenceIntersector(view) { TargetType = FindReferenceTarget.Face };
                foreach (var sample in samples)
                {
                    var origin = new XYZ(Revit.Feet(sample.X), Revit.Feet(sample.Y), from);
                    foreach (var hit in intersector.Find(origin, XYZ.BasisZ.Negate()).OrderBy(h => h.Proximity))
                    {
                        var element = doc.GetElement(hit.GetReference().ElementId);
                        if (categories != null && !categories.Contains(element.Category?.Name,
                                StringComparer.OrdinalIgnoreCase)) continue;
                        sample.Z = Revit.Metres(from - hit.Proximity);
                        sample.Element = element;
                        break;
                    }
                }
                transaction.RollBack();
            }
        }

        // A gap: nothing hit, below min_z, or a grid point lower than both opposite neighbours by 'drop'.
        private static void FindGaps(JObject args, List<Sample> samples, int columns)
        {
            var minZ = (double?)args["min_z"];
            var drop = (double?)args["drop"] ?? 0.3;

            for (var i = 0; i < samples.Count; i++)
            {
                var sample = samples[i];
                sample.Gap = sample.Z == null || sample.Z < minZ;
                if (sample.Gap || columns == 0) continue;

                var column = i % columns;
                var sunk = column > 0 && column < columns - 1 && Below(sample, samples[i - 1], samples[i + 1], drop);
                sample.Gap = sunk || (i >= columns && i + columns < samples.Count &&
                                      Below(sample, samples[i - columns], samples[i + columns], drop));
            }
        }

        private static bool Below(Sample s, Sample a, Sample b, double drop) =>
            a.Z != null && b.Z != null && s.Z < Math.Min(a.Z.Value, b.Z.Value) - drop;
    }
}
