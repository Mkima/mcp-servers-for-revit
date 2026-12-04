using System;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPSDK.API.Base;
using RevitMCPSDK.API.Interfaces;

namespace RevitMCPCommandSet.Tools
{
    /// <summary>
    /// A command that runs on the Revit UI thread. A tool only implements CommandName and Run.
    /// </summary>
    public abstract class ToolCommand : ExternalEventCommandBase
    {
        private ToolHandler Job => (ToolHandler)Handler;

        protected ToolCommand(UIApplication uiApp) : base(new ToolHandler(), uiApp) { }

        protected virtual int TimeoutMs => 110000;

        protected abstract object Run(UIApplication app, Document doc, JObject args);

        public override object Execute(JObject args, string requestId)
        {
            if (Job.Busy)
                throw new InvalidOperationException($"{CommandName}: the previous call is still running in Revit.");

            Job.Prepare(app => Run(app, ActiveDocument(app, args), args));

            if (!RaiseAndWaitForCompletion(TimeoutMs))
                throw new TimeoutException(
                    $"{CommandName} timed out. It may still be running: check the model before retrying.");

            if (Job.Error != null) throw new Exception(Job.Error.Message, Job.Error);
            return Job.Result;
        }

        private static Document ActiveDocument(UIApplication app, JObject args)
        {
            var doc = app.ActiveUIDocument?.Document
                      ?? throw new InvalidOperationException("No document is open.");
            var expected = (string)args?["document"];
            if (expected != null && !string.Equals(
                    System.IO.Path.GetFileNameWithoutExtension(expected),
                    System.IO.Path.GetFileNameWithoutExtension(doc.Title),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Active document is '{doc.Title}', expected '{expected}'.");
            return doc;
        }
    }

    internal sealed class ToolHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _done = new ManualResetEvent(false);
        private Func<UIApplication, object> _job;

        public bool Busy { get; private set; }
        public object Result { get; private set; }
        public Exception Error { get; private set; }

        public void Prepare(Func<UIApplication, object> job)
        {
            _job = job;
            Result = null;
            Error = null;
            Busy = true;
            _done.Reset();
        }

        public void Execute(UIApplication app)
        {
            try { Result = _job(app); }
            catch (Exception ex) { Error = ex; }
            finally
            {
                Busy = false;
                _done.Set();
            }
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000) => _done.WaitOne(timeoutMilliseconds);

        public string GetName() => "MCP tool";
    }
}
