import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { documentArg, revitTool } from "../utils/revitTool.js";

const rules = [
  "height", "latch", "sink", "wet_zone", "ip", "behind", "spacing", "two_way",
  "dedicated", "circuit", "breaker", "phase", "panel", "light_center",
] as const;

export function registerValidateElectricalLayoutTool(server: McpServer) {
  revitTool(
    server,
    "validate_electrical_layout",
    "Check the electrical layout against residential directives; returns violations only. " +
      "Whole-project circuit and phase checks run only without rooms.",
    {
      rules: z.array(z.enum(rules)).optional().describe("Default all"),
      rooms: z.array(z.string()).optional().describe("Default all"),
      limit: z.number().int().positive().optional(),
      ...documentArg,
    }
  );
}
