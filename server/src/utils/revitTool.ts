import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z, ZodRawShape } from "zod";
import { withRevitConnection } from "./ConnectionManager.js";

/** Arguments shared by tools. Spread into a tool's shape. */
export const documentArg = {
  document: z.string().optional().describe("Expected active document title"),
};
export const editArgs = {
  ...documentArg,
  dry_run: z.boolean().optional(),
};

/** Compact JSON text. A result with ok:false is reported as an error. */
export function toolResult(result: unknown) {
  return {
    content: [{ type: "text" as const, text: JSON.stringify(result) }],
    isError: (result as { ok?: boolean } | null)?.ok === false,
  };
}

export function toolError(error: unknown) {
  const message = error instanceof Error ? error.message : String(error);
  return { content: [{ type: "text" as const, text: message }], isError: true };
}

export function callRevit(command: string, args: object): Promise<any> {
  return withRevitConnection((client) => client.sendCommand(command, args));
}

/**
 * Registers a tool that forwards its arguments to the Revit command of the same name.
 * Descriptions and schemas must be constant: they are part of the client's cached prompt prefix.
 */
export function revitTool(server: McpServer, name: string, description: string, shape: ZodRawShape) {
  server.tool(name, description, shape, async (args: object) => {
    try {
      return toolResult(await callRevit(name, args));
    } catch (error) {
      return toolError(error);
    }
  });
}
