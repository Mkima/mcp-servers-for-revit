import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { documentArg, revitTool } from "../utils/revitTool.js";

export function registerSampleHeightsTool(server: McpServer) {
  revitTool(
    server,
    "sample_heights",
    "Top element and elevation under points or a grid (rays cast down). Rows [x,y,z,id], [x,y] if nothing. " +
      "gaps: nothing hit, below min_z, or a grid point sunk between its neighbours.",
    {
      points: z.array(z.array(z.number()).length(2)).optional(),
      bbox: z.array(z.number()).length(4).optional().describe("Grid [x0,y0,x1,y1]"),
      step: z.number().positive().optional().describe("Grid spacing, default 0.5"),
      from_z: z.number().optional().describe("Ray start elevation, to look under roofs"),
      categories: z.array(z.string()).optional().describe("Count only these categories"),
      min_z: z.number().optional(),
      drop: z.number().positive().optional().describe("Sunk depth, default 0.3"),
      limit: z.number().int().positive().optional().describe("Rows, default 50"),
      ...documentArg,
    }
  );
}
