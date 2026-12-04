import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { editArgs, revitTool } from "../utils/revitTool.js";

export function registerSaveDocumentTool(server: McpServer) {
  revitTool(
    server,
    "save_document",
    "Save the document and verify the file. dry_run only reports unsaved_changes.",
    {
      checkpoint: z.boolean().optional().describe("Also copy the saved file to a dated copy beside it"),
      ...editArgs,
    }
  );
}
