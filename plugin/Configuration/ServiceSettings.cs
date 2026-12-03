using Newtonsoft.Json;

namespace revit_mcp_plugin.Configuration
{
    /// <summary>
    /// <para>Service settings.</para>
    /// </summary>
    public class ServiceSettings
    {
        /// <summary>
        /// <para>Log level.</para>
        /// </summary>
        [JsonProperty("logLevel")]
        public string LogLevel { get; set; } = "Info";

        /// <summary>
        /// <para>Socket service port.</para>
        /// </summary>
        [JsonProperty("port")]
        public int Port { get; set; } = 8080;

        /// <summary>
        /// <para>
        /// Automatically answer/dismiss Revit modal dialogs so they don't block MCP commands.
        /// </para>
        /// </summary>
        [JsonProperty("suppressModalDialogs")]
        public bool SuppressModalDialogs { get; set; } = true;

        /// <summary>
        /// <para>
        /// Automatically resolve transaction failures (delete warnings, roll back on
        /// unresolvable errors) before they surface as blocking dialogs.
        /// </para>
        /// </summary>
        [JsonProperty("suppressTransactionFailures")]
        public bool SuppressTransactionFailures { get; set; } = true;

    }
}
