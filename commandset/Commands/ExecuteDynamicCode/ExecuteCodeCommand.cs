using System;
using System.CodeDom.Compiler;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Microsoft.CSharp;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Tools;

namespace RevitMCPCommandSet.Commands.ExecuteDynamicCode
{
    /// <summary>
    /// Compiles and runs C# in Revit. Success means no exception, no Revit error and a real commit.
    /// </summary>
    public class ExecuteCodeCommand : ToolCommand
    {
        public ExecuteCodeCommand(UIApplication uiApp) : base(uiApp) { }

        // The command set is loaded with LoadFrom, so scripts need help to bind to it.
        static ExecuteCodeCommand() =>
            AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
                AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.FullName == e.Name);

        public override string CommandName => "send_code_to_revit";

        protected override object Run(UIApplication app, Document doc, JObject args)
        {
            var code = (string)args["code"] ?? throw new ArgumentException("Missing 'code'.");
            var parameters = args["parameters"]?.ToObject<object[]>() ?? Array.Empty<object>();
            // "none": the code manages its own transactions, or needs none (e.g. EditFamily).
            var auto = (string)args["transactionMode"] != "none";

            MethodInfo method;
            try { method = Compile(code); }
            catch (Exception ex) { return new JObject { ["ok"] = false, ["error"] = ex.Message }; }

            // Serialized before the commit, so an unserializable return value rolls back.
            Func<string> invoke = () => JsonConvert.SerializeObject(method.Invoke(null, new object[] { doc, parameters }));

            var failures = new FailureCapture();
            var rolledBack = false;
            string output = null;
            string error = null;
            try
            {
                if (auto)
                {
                    rolledBack = true;
                    using (var transaction = new Transaction(doc, "Execute AI code"))
                    {
                        transaction.Start();
                        failures.Attach(transaction);
                        output = invoke();
                        rolledBack = transaction.Commit() != TransactionStatus.Committed;
                    }
                }
                else
                {
                    // The code's transactions have no preprocessor of ours, so watch the application event.
                    EventHandler<FailuresProcessingEventArgs> watch = (sender, e) =>
                    {
                        failures.PreprocessFailures(e.GetFailuresAccessor());
                        if (e.GetProcessingResult() == FailureProcessingResult.ProceedWithRollBack) rolledBack = true;
                    };
                    app.Application.FailuresProcessing += watch;
                    try { output = invoke(); }
                    finally { app.Application.FailuresProcessing -= watch; }
                }
            }
            catch (Exception ex)
            {
                while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
                error = $"{ex.GetType().Name}: {ex.Message}";
            }

            if (!auto && doc.IsModifiable) error = error ?? "The code left a transaction open: it was not committed.";
            if (error == null && rolledBack) error = "Revit rolled back the transaction.";
            if (error == null && failures.Errors.Count > 0) error = "Revit reported errors: check what was committed.";

            var result = new JObject { ["ok"] = error == null };
            if (rolledBack) result["rolled_back"] = true;
            if (error != null) result["error"] = error;
            else if (output != "null") result["result"] = new JRaw(output);
            if (failures.Errors.Count > 0) result["failures"] = new JArray(failures.Errors);
            if (failures.Warnings.Count > 0) result["warnings"] = new JArray(failures.Warnings);
            return result;
        }

        private static MethodInfo Compile(string code)
        {
            const string header = @"using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Tools;
namespace AIGeneratedCode
{
public static class CodeExecutor
{
public static object Execute(Document document, object[] parameters)
{
";
            const string footer = "\n}\n}\n}\n";

            var options = new CompilerParameters
            {
                GenerateInMemory = true,
                ReferencedAssemblies =
                {
                    "System.dll",
                    "System.Core.dll",
                    typeof(Document).Assembly.Location,
                    typeof(UIApplication).Assembly.Location,
                    typeof(Revit).Assembly.Location,  // shared helpers
                    typeof(JToken).Assembly.Location
                }
            };

            using (var provider = new CSharpCodeProvider())
            {
                var compiled = provider.CompileAssemblyFromSource(options, header + code + footer);
                if (!compiled.Errors.HasErrors)
                    return compiled.CompiledAssembly.GetType("AIGeneratedCode.CodeExecutor").GetMethod("Execute");

                // Report lines as numbered in the caller's code; errors in the wrapper get none.
                var offset = header.Count(c => c == '\n');
                var length = code.Count(c => c == '\n') + 1;
                var errors = compiled.Errors.Cast<CompilerError>()
                    .Where(e => !e.IsWarning)
                    .Take(5)
                    .Select(e =>
                    {
                        var line = e.Line - offset;
                        var at = line >= 1 && line <= length ? $"line {line}: " : "";
                        return $"{at}{e.ErrorNumber} {e.ErrorText}";
                    });
                throw new Exception("Compile error:\n" + string.Join("\n", errors));
            }
        }
    }
}
