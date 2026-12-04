import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { editArgs, revitTool } from "../utils/revitTool.js";

export function registerLoadFamilyTool(server: McpServer) {
  revitTool(
    server,
    "load_family",
    "Load an .rfa and return its types. Without path: list loaded electrical types with kind and host.",
    {
      path: z.string().optional().describe(".rfa path on the Revit machine; dry_run only lists its types"),
      types: z.array(z.string()).optional().describe("Load only these types of the file"),
      name_contains: z.string().optional(),
      limit: z.number().int().positive().optional(),
      ...editArgs,
    }
  );
}
