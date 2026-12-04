using System;
using System.IO;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RevitMCPCommandSet.Tools
{
    /// <summary>Saves the document, optionally copies it to a dated checkpoint, and verifies the file.</summary>
    public sealed class SaveDocumentCommand : ToolCommand
    {
        public SaveDocumentCommand(UIApplication uiApp) : base(uiApp) { }

        public override string CommandName => "save_document";

        protected override object Run(UIApplication app, Document doc, JObject args)
        {
            var path = doc.PathName;
            if (!File.Exists(path))
                throw new InvalidOperationException(
                    "The document has no local file (never saved, or a cloud model). Save it once in Revit.");

            if ((bool?)args["dry_run"] ?? false)
                return Report(doc, path, dryRun: true);

            var modified = doc.IsModified;
            var writtenBefore = File.GetLastWriteTimeUtc(path);
            doc.Save();

            var file = new FileInfo(path);
            if (!file.Exists || file.Length == 0 || modified && file.LastWriteTimeUtc == writtenBefore)
                throw new IOException($"Save was not written to {path}.");

            if (!((bool?)args["checkpoint"] ?? false))
                return Report(doc, path);

            var copy = Path.Combine(file.DirectoryName,
                $"{Path.GetFileNameWithoutExtension(path)}_{DateTime.Now:yyyyMMdd-HHmmss}{file.Extension}");
            File.Copy(path, copy);
            if (new FileInfo(copy).Length != file.Length)
                throw new IOException($"Checkpoint {copy} is incomplete.");
            return Report(doc, copy);
        }

        private static JObject Report(Document doc, string path, bool dryRun = false)
        {
            var result = new JObject { ["ok"] = true };
            if (dryRun) result["dry_run"] = true;
            result["path"] = path;
            result["bytes"] = new FileInfo(path).Length;
            result["unsaved_changes"] = doc.IsModified;
            return result;
        }
    }
}
