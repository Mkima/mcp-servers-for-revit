import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { revitTool } from "../utils/revitTool.js";
import { categoriesArg, listArgs } from "../utils/listArgs.js";

export function registerAnalyzeModelStatisticsTool(server: McpServer) {
  revitTool(
    server,
    "analyze_model_statistics",
    "Element counts by category, level and type. Filters apply to those counts.",
    { categories: categoriesArg, ...listArgs }
  );
}
