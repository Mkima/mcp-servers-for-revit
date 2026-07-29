import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";

export function registerListElectricalConnectionsTool(server: McpServer) {
  server.tool(
    "list_electrical_connections",
    "Lists all electrical elements (switches, lamps, outlets, panels) and their circuit connectivity within a room or full project. Returns wiring relationships for compliance review.",
    {
      room_id: z
        .string()
        .optional()
        .describe("Room ID from get_spatial_topology (e.g., 'Rm_101'). Null for entire project."),
      include_infrastructure: z
        .boolean()
        .default(true)
        .describe("Include cable trays and conduits in results"),
    },
    async (args, extra) => {
      const params = {
        room_id: args.room_id ?? null,
        include_infrastructure: args.include_infrastructure,
      };

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("list_electrical_connections", params);
        });

        return {
          content: [
            {
              type: "text",
              text: JSON.stringify(response, null, 2),
            },
          ],
        };
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: JSON.stringify({
                success: false,
                error: `List electrical connections failed: ${error instanceof Error ? error.message : String(error)}`
              }, null, 2),
            },
          ],
        };
      }
    }
  );
}