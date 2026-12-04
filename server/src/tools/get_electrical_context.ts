import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { documentArg, revitTool } from "../utils/revitTool.js";

export function registerGetElectricalContextTool(server: McpServer) {
  revitTool(
    server,
    "get_electrical_context",
    "What is needed to lay out electrics in rooms (metres): boundary; wall segments (seg) with from/to and free spans; " +
      "doors (latch jamb offset, swing) and windows; furniture; wet fixtures; ceiling height; light_at (ceiling light centre); " +
      "devices and circuits. Offsets run from a segment's `from`; heights from the room's floor. Without rooms: room index.",
    {
      rooms: z.array(z.string()).optional().describe("Room ids, numbers or names"),
      ...documentArg,
    }
  );
}
