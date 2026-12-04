import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { documentArg, revitTool } from "../utils/revitTool.js";

export function registerQueryElementsTool(server: McpServer) {
  revitTool(
    server,
    "query_elements",
    "Find elements; filters combine. Returns `total` and rows sorted by id. Metres.",
    {
      category: z.string().optional().describe('e.g. "Walls" or "OST_Walls"'),
      name_contains: z.string().optional().describe("Matches family, type or element name"),
      level: z.string().optional(),
      bbox: z.array(z.number()).length(6).optional().describe("[minX,minY,minZ,maxX,maxY,maxZ], intersecting"),
      ids: z.array(z.number().int()).optional(),
      key: z.string().optional(),
      fields: z
        .array(z.string())
        .optional()
        .describe("category, name, level, bbox, key, or parameter names. Default: category, name"),
      limit: z.number().int().positive().optional().describe("Default 50"),
      summary_only: z.boolean().optional().describe("Counts by category"),
      ...documentArg,
    }
  );
}
