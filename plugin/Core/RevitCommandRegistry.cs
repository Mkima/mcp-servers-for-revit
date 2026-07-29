using RevitMCPSDK.API.Interfaces;
using revit_mcp_plugin.Utils;
using System.Collections.Generic;

namespace revit_mcp_plugin.Core
{
    public class RevitCommandRegistry : ICommandRegistry
    {
        private readonly Dictionary<string, IRevitCommand> _commands = new Dictionary<string, IRevitCommand>();
        private readonly ILogger _logger;

        public RevitCommandRegistry(ILogger logger)
        {
            _logger = logger;
        }

        public void RegisterCommand(IRevitCommand command)
        {
            _commands[command.CommandName] = command;
            var version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            _logger.Info($"[RevitCommandRegistry] Registered command: {command.CommandName} v{version}");
        }

        public bool TryGetCommand(string commandName, out IRevitCommand command)
        {
            return _commands.TryGetValue(commandName, out command);
        }

        public void ClearCommands()
        {
            _commands.Clear();
        }

        public IEnumerable<string> GetRegisteredCommands()
        {
            return _commands.Keys;
        }
    }
}
