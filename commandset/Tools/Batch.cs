using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Tools
{
    /// <summary>Element ids touched by one batch item.</summary>
    public sealed class Changes
    {
        public List<long> Created { get; } = new List<long>();
        public List<long> Changed { get; } = new List<long>();
        public List<long> Deleted { get; } = new List<long>();
        public List<long> Skipped { get; } = new List<long>();

        public void Add(Changes other)
        {
            Created.AddRange(other.Created);
            Changed.AddRange(other.Changed);
            Deleted.AddRange(other.Deleted);
            Skipped.AddRange(other.Skipped);
        }
    }

    /// <summary>Records warnings and errors, and rolls back on errors instead of resolving them silently.</summary>
    public sealed class FailureCapture : IFailuresPreprocessor
    {
        public SortedSet<string> Warnings { get; } = new SortedSet<string>(StringComparer.Ordinal);
        public SortedSet<string> Errors { get; } = new SortedSet<string>(StringComparer.Ordinal);

        public void Attach(Transaction transaction)
        {
            var options = transaction.GetFailureHandlingOptions();
            options.SetFailuresPreprocessor(this);
            options.SetClearAfterRollback(true);
            transaction.SetFailureHandlingOptions(options);
        }

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            var failed = false;
            foreach (var failure in accessor.GetFailureMessages())
            {
                if (failure.GetSeverity() == FailureSeverity.Warning)
                {
                    Warnings.Add(failure.GetDescriptionText());
                    accessor.DeleteWarning(failure);
                }
                else
                {
                    Errors.Add(failure.GetDescriptionText());
                    failed = true;
                }
            }
            return failed ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
        }
    }

    public static class Batch
    {
        /// <summary>
        /// Applies items in one transaction, each in its own sub-transaction. A rolled-back commit
        /// is reported as a failure with no changes.
        /// </summary>
        public static JObject Run(Document doc, string name, JObject args, IEnumerable<JToken> items,
            Action<JObject, Changes> apply)
        {
            var dryRun = (bool?)args["dry_run"] ?? false;
            var done = new Changes();
            var errors = new JArray();
            var failures = new FailureCapture();
            var rolledBack = false;

            using (var transaction = new Transaction(doc, name))
            {
                transaction.Start();
                failures.Attach(transaction);

                var index = 0;
                foreach (JObject item in items)
                {
                    var changes = new Changes();
                    using (var step = new SubTransaction(doc))
                    {
                        step.Start();
                        try
                        {
                            apply(item, changes);
                            step.Commit();
                            done.Add(changes);
                        }
                        catch (Exception ex)
                        {
                            step.RollBack();
                            errors.Add(new JObject
                            {
                                ["item"] = item["key"] ?? item["id"] ?? index,
                                ["error"] = ex.Message
                            });
                        }
                    }
                    index++;
                }

                if (dryRun) transaction.RollBack();
                else rolledBack = transaction.Commit() != TransactionStatus.Committed;
            }

            if (!dryRun && !rolledBack)
            {
                // Revit can remove elements while committing.
                var lost = done.Created.Where(id => doc.GetElement(Revit.Id(id)) == null).ToList();
                if (lost.Count > 0)
                {
                    done.Created.RemoveAll(lost.Contains);
                    errors.Add(new JObject { ["error"] = $"Removed by Revit on commit: {string.Join(",", lost)}" });
                }
            }

            // The plugin also handles failures globally, so a commit can succeed despite a recorded error.
            var ok = errors.Count == 0 && failures.Errors.Count == 0 && !rolledBack;
            var result = new JObject { ["ok"] = ok };
            if (dryRun) result["dry_run"] = true;
            if (rolledBack) result["rolled_back"] = true;
            if (!rolledBack)
            {
                Report(result, "created", done.Created, dryRun);
                Report(result, "changed", done.Changed.Distinct().ToList(), dryRun);
                Report(result, "deleted", done.Deleted, dryRun);
                Report(result, "skipped", done.Skipped, dryRun);
            }
            if (errors.Count > 0) result["errors"] = errors;
            if (failures.Errors.Count > 0) result["failures"] = new JArray(failures.Errors);
            if (failures.Warnings.Count > 0) result["warnings"] = new JArray(failures.Warnings);
            return result;
        }

        // A dry run returns counts: the ids of rolled-back elements are meaningless.
        private static void Report(JObject result, string field, List<long> ids, bool dryRun)
        {
            if (ids.Count == 0) return;
            result[field] = dryRun ? (JToken)ids.Count : new JArray(ids);
        }
    }
}
