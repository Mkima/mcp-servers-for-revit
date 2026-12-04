using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Tools
{
    /// <summary>
    /// Exports a view to a temporary PNG; the server reads and deletes it. Crop and 3D set-up are
    /// made inside a transaction group that is rolled back, so the model is not changed.
    /// </summary>
    public class ExportViewImageCommand : ToolCommand
    {
        public ExportViewImageCommand(UIApplication uiApp) : base(uiApp) { }

        public override string CommandName => "export_view_image";

        protected override object Run(UIApplication app, Document doc, JObject args)
        {
            var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "revit-mcp-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(folder);

            using (var group = new TransactionGroup(doc, "Export view image"))
            {
                group.Start();
                View view;
                using (var transaction = new Transaction(doc, "Prepare view"))
                {
                    transaction.Start();
                    view = Prepare(app, doc, args);
                    if (transaction.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit could not prepare the view.");
                }

                var options = new ImageExportOptions
                {
                    ExportRange = ExportRange.SetOfViews,
                    FilePath = System.IO.Path.Combine(folder, "view"),
                    HLRandWFViewsFileType = ImageFileType.PNG,
                    ShadowViewsFileType = ImageFileType.PNG,
                    ImageResolution = ImageResolution.DPI_72,
                    ZoomType = ZoomFitType.FitToPage,
                    FitDirection = FitDirectionType.Horizontal,
                    PixelSize = (int?)args["px"] ?? 1200
                };
                options.SetViewsAndSheets(new List<ElementId> { view.Id });
                var name = view.Name;
                doc.ExportImage(options);
                group.RollBack();

                var file = System.IO.Directory.GetFiles(folder, "*.png").FirstOrDefault()
                           ?? throw new InvalidOperationException("Revit exported no image.");
                return new JObject
                {
                    ["file"] = file,
                    ["view"] = (string)args["view"] == "3d" ? "3d" : name
                };
            }
        }

        private static View Prepare(UIApplication app, Document doc, JObject args)
        {
            var wanted = (string)args["view"];
            var bbox = args["bbox"]?.Values<double>().ToArray();
            if (bbox != null && bbox.Length != 4 && bbox.Length != 6)
                throw new ArgumentException("bbox is [x0,y0,x1,y1] or [x0,y0,z0,x1,y1,z1].");

            if (string.Equals(wanted, "3d", StringComparison.OrdinalIgnoreCase))
                return Temporary3D(doc, (string)args["from"] ?? "sw", bbox);

            var view = wanted == null ? app.ActiveUIDocument.ActiveView : Find(doc, wanted);
            if (!view.CanBePrinted) throw new ArgumentException($"View '{view.Name}' cannot be exported.");
            if (bbox != null) Crop(view as ViewPlan ?? throw new ArgumentException("bbox needs a plan view or '3d'."), bbox);
            return view;
        }

        private static View Find(Document doc, string wanted)
        {
            if (long.TryParse(wanted, out var id))
                return Revit.Get(doc, id) as View ?? throw new ArgumentException($"Element {id} is not a view.");

            var matches = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                .Where(v => !v.IsTemplate && string.Equals(v.Name, wanted, StringComparison.OrdinalIgnoreCase))
                .ToList();
            // A floor plan and a ceiling plan usually share the level's name.
            if (matches.Count > 1) matches = matches.Where(v => v.ViewType == ViewType.FloorPlan).ToList();
            return matches.Count == 1
                ? matches[0]
                : throw new ArgumentException($"No single view '{wanted}': use its id.");
        }

        // Orthographic view looking down at 35 degrees from a compass corner, or straight down.
        private static View3D Temporary3D(Document doc, string from, double[] bbox)
        {
            var type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>().First(t => t.ViewFamily == ViewFamily.ThreeDimensional);
            var view = View3D.CreateIsometric(doc, type.Id);
            view.ViewTemplateId = ElementId.InvalidElementId;
            view.DetailLevel = ViewDetailLevel.Fine;
            view.DisplayStyle = DisplayStyle.ShadingWithEdges;
            view.AreAnnotationCategoriesHidden = true;

            XYZ forward, up;
            if (from == "top")
            {
                forward = XYZ.BasisZ.Negate();
                up = XYZ.BasisY;
            }
            else
            {
                // Camera at the named corner, looking towards the opposite one.
                var dx = from.EndsWith("w") ? 1 : -1;
                var dy = from.StartsWith("s") ? 1 : -1;
                forward = new XYZ(dx, dy, -1).Normalize();
                up = new XYZ(dx, dy, 2).Normalize();
            }
            view.SetOrientation(new ViewOrientation3D(XYZ.Zero, up, forward));

            if (bbox != null)
            {
                var flat = bbox.Length == 4;
                view.SetSectionBox(new BoundingBoxXYZ
                {
                    Min = new XYZ(Revit.Feet(bbox[0]), Revit.Feet(bbox[1]), Revit.Feet(flat ? -100 : bbox[2])),
                    Max = new XYZ(Revit.Feet(bbox[flat ? 2 : 3]), Revit.Feet(bbox[flat ? 3 : 4]),
                        Revit.Feet(flat ? 100 : bbox[5]))
                });
                var sectionBox = new ElementId(BuiltInCategory.OST_SectionBox);
                if (view.CanCategoryBeHidden(sectionBox)) view.SetCategoryHidden(sectionBox, true);
            }
            return view;
        }

        private static void Crop(ViewPlan view, double[] bbox)
        {
            double x1 = bbox[bbox.Length == 4 ? 2 : 3], y1 = bbox[bbox.Length == 4 ? 3 : 4];
            double x0 = bbox[0], y0 = bbox[1];

            view.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP)?.Set(ElementId.InvalidElementId);
            view.CropBoxActive = true;
            view.CropBoxVisible = false;
            view.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE)?.Set(1);

            // The crop box has its own coordinates, which differ on a rotated view.
            var box = view.CropBox;
            var toBox = box.Transform.Inverse;
            var corners = new[] { new[] { x0, y0 }, new[] { x1, y0 }, new[] { x1, y1 }, new[] { x0, y1 } }
                .Select(c => toBox.OfPoint(new XYZ(Revit.Feet(c[0]), Revit.Feet(c[1]), 0)))
                .ToList();
            box.Min = new XYZ(corners.Min(p => p.X), corners.Min(p => p.Y), box.Min.Z);
            box.Max = new XYZ(corners.Max(p => p.X), corners.Max(p => p.Y), box.Max.Z);
            view.CropBox = box;
        }
    }
}
