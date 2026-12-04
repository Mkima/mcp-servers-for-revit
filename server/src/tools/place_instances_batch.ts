import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { editArgs, revitTool } from "../utils/revitTool.js";

const item = z.object({
  key: z.string().describe("Stable id; reusing it updates that instance"),
  type: z.string().optional().describe('"Family: Type"; required when new'),
  point: z.array(z.number()).min(2).max(3).optional().describe("[x,y,z] m; no z: on the level"),
  level: z.string().optional(),
  rotation: z.number().optional().describe("Degrees CCW"),
  host: z.number().int().optional().describe("Host element id; face families use its face nearest the point"),
  params: z.record(z.union([z.string(), z.number(), z.boolean()])).optional().describe("Instance parameters"),
});

export function registerPlaceInstancesBatchTool(server: McpServer) {
  revitTool(
    server,
    "place_instances_batch",
    "Place or update family instances by key. Omitted fields stay unchanged; a new host or level may recreate the instance.",
    { items: z.array(item).min(1), ...editArgs }
  );
}
