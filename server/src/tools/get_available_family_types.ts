import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { revitTool } from "../utils/revitTool.js";
import { categoriesArg, listArgs } from "../utils/listArgs.js";

export function registerGetAvailableFamilyTypesTool(server: McpServer) {
  revitTool(
    server,
    "get_available_family_types",
    "List loaded family types, and wall, floor and roof types.",
    { categories: categoriesArg, ...listArgs }
  );
}
