using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using RevitMCPSDK.API.Interfaces;

namespace revit_mcp_plugin.Core
{
    /// <summary>
    /// <para>
    /// Makes the plugin non-interactive by automatically answering Revit modal dialogs and
    /// resolving transaction failures. Without this, a dialog raised while a command handler
    /// runs on the Revit UI thread blocks that thread (Revit pumps its own modal message loop),
    /// so the handler never completes, the socket thread times out, and the dialog sits open
    /// waiting for a human.
    /// </para>
    /// </summary>
    internal class DialogSuppressor
    {
        // Win32 dialog result ids used by MessageBoxShowingEventArgs.OverrideResult.
        private const int IdOk = 1;
        private const int IdCancel = 2;
        private const int IdNo = 7;

        private readonly UIApplication _uiApp;
        private readonly ILogger _logger;
        private readonly bool _suppressDialogs;
        private readonly bool _suppressFailures;

        /// <summary>
        /// <para>
        /// Explicit per-dialog overrides, consulted before the keyword heuristic. Key is the
        /// Revit <c>DialogId</c>; value is the <see cref="TaskDialogResult"/> to return. Add
        /// entries here as new blocking dialogs are discovered via the log.
        /// </para>
        /// </summary>
        private static readonly Dictionary<string, TaskDialogResult> KnownDialogResults =
            new Dictionary<string, TaskDialogResult>(StringComparer.OrdinalIgnoreCase)
            {
                // Example: { "TaskDialog_Unresolved_References", TaskDialogResult.Cancel },
            };

        public DialogSuppressor(UIApplication uiApp, ILogger logger,
            bool suppressDialogs, bool suppressFailures)
        {
            _uiApp = uiApp;
            _logger = logger;
            _suppressDialogs = suppressDialogs;
            _suppressFailures = suppressFailures;
        }

        public void Subscribe()
        {
            if (_suppressDialogs)
                _uiApp.DialogBoxShowing += OnDialogBoxShowing;
            if (_suppressFailures)
                _uiApp.Application.FailuresProcessing += OnFailuresProcessing;
        }

        public void Unsubscribe()
        {
            try { _uiApp.DialogBoxShowing -= OnDialogBoxShowing; } catch { }
            try { _uiApp.Application.FailuresProcessing -= OnFailuresProcessing; } catch { }
        }

        private void OnDialogBoxShowing(object sender, DialogBoxShowingEventArgs args)
        {
            try
            {
                if (args is TaskDialogShowingEventArgs taskArgs)
                {
                    TaskDialogResult result = ChooseTaskDialogResult(
                        taskArgs.DialogId, taskArgs.Message);
                    _logger.Info("Auto-answering TaskDialog '{0}' with '{1}'. Message: {2}",
                        taskArgs.DialogId, result, taskArgs.Message);
                    taskArgs.OverrideResult((int)result);
                }
                else if (args is MessageBoxShowingEventArgs msgArgs)
                {
                    int result = DeclineByText(msgArgs.DialogId, msgArgs.Message)
                        ? IdNo
                        : IdOk;
                    _logger.Info("Auto-answering MessageBox '{0}' with '{1}'. Message: {2}",
                        msgArgs.DialogId, result == IdOk ? "OK" : "No", msgArgs.Message);
                    msgArgs.OverrideResult(result);
                }
                else
                {
                    // Unknown dialog subtype: dismiss safely (Cancel) and log so it can be
                    // mapped explicitly later.
                    _logger.Warning("Auto-dismissing unrecognized dialog '{0}' ({1}) with Cancel.",
                        args.DialogId, args.GetType().Name);
                    args.OverrideResult(IdCancel);
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to auto-handle dialog '{0}': {1}",
                    args?.DialogId, ex.Message);
            }
        }

        /// <summary>
        /// <para>
        /// Smart per-dialog mapping: pure error/info dialogs are acknowledged (OK); yes/no or
        /// "continue?" confirmations are declined (Cancel) so destructive actions are never
        /// auto-confirmed. Known dialog ids take precedence over the keyword heuristic.
        /// </para>
        /// </summary>
        private TaskDialogResult ChooseTaskDialogResult(string dialogId, string message)
        {
            if (!string.IsNullOrEmpty(dialogId) &&
                KnownDialogResults.TryGetValue(dialogId, out TaskDialogResult known))
                return known;

            return DeclineByText(dialogId, message)
                ? TaskDialogResult.Cancel
                : TaskDialogResult.Ok;
        }

        /// <summary>
        /// <para>Heuristic: does the dialog look like a confirmation we should decline?</para>
        /// </summary>
        private static bool DeclineByText(string dialogId, string message)
        {
            string text = ((dialogId ?? string.Empty) + " " + (message ?? string.Empty))
                .ToLowerInvariant();

            // Use Contains(string) only (the Contains(string, StringComparison) overload does
            // not exist on net48, which this project also targets).
            return text.Contains("continue")
                || text.Contains("do you want")
                || text.Contains("would you like")
                || text.Contains("overwrite")
                || text.Contains("delete")
                || text.Contains("remove")
                || text.Contains("?");
        }

        private void OnFailuresProcessing(object sender, FailuresProcessingEventArgs e)
        {
            try
            {
                FailuresAccessor fa = e.GetFailuresAccessor();
                IList<FailureMessageAccessor> messages = fa.GetFailureMessages();
                if (messages == null || messages.Count == 0)
                    return; // nothing to do; leave the default processing result

                int deletedWarnings = 0;
                int resolvedErrors = 0;
                int unresolvedErrors = 0;

                foreach (FailureMessageAccessor fm in messages)
                {
                    FailureSeverity severity = fm.GetSeverity();
                    if (severity == FailureSeverity.Warning)
                    {
                        fa.DeleteWarning(fm);
                        deletedWarnings++;
                    }
                    else if (fm.HasResolutions())
                    {
                        fa.ResolveFailure(fm);
                        resolvedErrors++;
                    }
                    else
                    {
                        unresolvedErrors++;
                    }
                }

                if (unresolvedErrors > 0)
                {
                    _logger.Warning(
                        "FailuresProcessing: {0} warning(s) deleted, {1} error(s) resolved, {2} unresolvable error(s) -> rolling back.",
                        deletedWarnings, resolvedErrors, unresolvedErrors);
                    e.SetProcessingResult(FailureProcessingResult.ProceedWithRollBack);
                }
                else
                {
                    _logger.Info(
                        "FailuresProcessing: {0} warning(s) deleted, {1} error(s) resolved -> committing.",
                        deletedWarnings, resolvedErrors);
                    e.SetProcessingResult(FailureProcessingResult.ProceedWithCommit);
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to auto-handle transaction failures: {0}", ex.Message);
            }
        }
    }
}
