import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { documentArg, revitTool } from "../utils/revitTool.js";

export function registerFindPlaceholdersTool(server: McpServer) {
  revitTool(
    server,
    "find_placeholders",
    "Stand-ins for real families (DirectShapes, in-place families): counts and rows [id,kind,category,name,box].",
    {
      categories: z.array(z.string()).optional(),
      limit: z.number().int().positive().optional().describe("Rows, default 50"),
      ...documentArg,
    }
  );
}
