import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { editArgs, revitTool } from "../utils/revitTool.js";

// A new schema per use, so the JSON schema has no $ref.
const params = () => z.record(z.union([z.string(), z.number(), z.boolean()])).optional();

export function registerSetParametersBatchTool(server: McpServer) {
  revitTool(
    server,
    "set_parameters_batch",
    "Set parameters on many elements: per-element `items`, and/or one `params` set for all `ids`. " +
      'Numbers are m, m², m³ or degrees; give other units as text, e.g. "230 V". Each element is all-or-nothing.',
    {
      items: z
        .array(z.object({ id: z.number().int().optional(), key: z.string().optional(), params: params() }))
        .optional(),
      ids: z.array(z.number().int()).optional(),
      params: params(),
      ...editArgs,
    }
  );
}
