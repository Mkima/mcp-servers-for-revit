import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { editArgs, revitTool } from "../utils/revitTool.js";

const keys = z.array(z.string());

const device = z.object({
  key: z.string(),
  id: z.number().int().optional().describe("Adopt this existing element under key"),
  type: z.string().optional().describe('"Family: Type"'),
  room: z.string().optional(),
  seg: z.number().int().optional().describe("Wall segment from get_electrical_context"),
  offset: z.number().optional().describe("Along seg to the device centre"),
  height: z.number().optional().describe("Above the floor; off walls defaults to ceiling"),
  at: z.array(z.number()).min(2).max(2).optional().describe("[x,y] off walls"),
  use: z
    .enum(["bedside", "counter", "tv", "media", "vanity", "washer", "dedicated", "sconce", "mirror", "step", "intercom"])
    .optional()
    .describe("Sets height rule; washer/dedicated need own circuit"),
  ip: z.string().optional().describe("e.g. IP44"),
  distribution_system: z.string().optional().describe("Panels only"),
});

export function registerApplyElectricalLayoutTool(server: McpServer) {
  revitTool(
    server,
    "apply_electrical_layout",
    "Create or update electrical devices, switch links, circuits and panels by stable key (metres). " +
      "A new key is created; a known key is updated from the given fields (moves in plan only with seg or at). " +
      "Wall position = room+seg+offset+height; off walls = room+at; a light with only room is centred. Re-running is safe.",
    {
      devices: z.array(device).optional(),
      links: z
        .array(z.object({ switches: keys.min(1), lights: keys }))
        .optional()
        .describe("Full membership; 2+ switches = multi-way. Sets Switch ID to the first switch key"),
      circuits: z
        .array(
          z.object({
            id: z.string(),
            devices: keys.optional().describe("Full membership"),
            panel: z.string().optional().describe("Panel device key"),
            breaker_a: z.number().optional(),
            phase: z.enum(["L1", "L2", "L3"]).optional(),
          })
        )
        .optional(),
      delete: keys.optional().describe("Device keys"),
      ...editArgs,
    }
  );
}
