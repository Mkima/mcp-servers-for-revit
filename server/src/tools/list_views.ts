import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { revitTool } from "../utils/revitTool.js";
import { listArgs } from "../utils/listArgs.js";

export function registerListViewsTool(server: McpServer) {
  revitTool(server, "list_views", "List views (not templates) and the current view id.", {
    view_type: z.string().optional().describe("e.g. FloorPlan, Section, Schedule, DrawingSheet"),
    ...listArgs,
  });
}
