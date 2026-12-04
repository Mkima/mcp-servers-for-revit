import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { editArgs, revitTool } from "../utils/revitTool.js";

// A function, so each use is inlined in the JSON schema instead of becoming a $ref.
const point = () => z.array(z.number());

const item = z.object({
  key: z.string().describe("Stable id; new key adds, known key updates"),
  kind: z.enum(["level", "wall", "floor", "ceiling", "door", "window", "room"]),
  delete: z.boolean().optional(),
  id: z.number().int().optional().describe("Adopt an existing element under this key"),
  type: z.string().optional().describe("'Family: Type' or type name"),
  level: z.string().optional(),
  name: z.string().optional(),
  number: z.string().optional(),
  elevation: z.number().optional().describe("level"),
  from: point().optional().describe("wall centreline start [x,y]"),
  to: point().optional(),
  height: z.number().optional().describe("wall, unconnected"),
  top: z.string().optional().describe("wall top level"),
  base_offset: z.number().optional(),
  host: z.union([z.string(), z.number()]).optional().describe("door/window: wall key or id"),
  at: point().optional().describe("door/window centre or room point [x,y]"),
  sill: z.number().optional(),
  hand_flipped: z.boolean().optional(),
  facing_flipped: z.boolean().optional(),
  outline: z.array(point()).optional().describe("floor/ceiling [[x,y],...]"),
  holes: z.array(z.array(point())).optional(),
  offset: z.number().optional().describe("floor/ceiling height above level"),
  params: z.record(z.union([z.string(), z.number(), z.boolean()])).optional(),
});

export function registerApplyBuildingLayoutTool(server: McpServer) {
  revitTool(
    server,
    "apply_building_layout",
    "Add, update or delete levels, walls, doors, windows, floors, ceilings and rooms by key (metres). " +
      "Updates change only the given fields; a new floor/ceiling outline or door host replaces the element.",
    { items: z.array(item).min(1), ...editArgs }
  );
}
