import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { documentArg, revitTool } from "../utils/revitTool.js";

export function registerSendCodeToRevitTool(server: McpServer) {
  revitTool(
    server,
    "send_code_to_revit",
    "Run C# 5 as the body of `object Execute(Document document, object[] parameters)`; return a JSON-serializable value. " +
      "Usings: System, System.Collections.Generic, Autodesk.Revit.DB, Autodesk.Revit.UI. Revit units are feet. " +
      "Helpers: Revit.Feet, Metres, Point, Json, Box, Id, Get, FindType, FindLevel, SetParameter, GetKey, SetKey, FindByKey.",
    {
      code: z.string(),
      parameters: z.array(z.string()).optional(),
      transactionMode: z
        .enum(["auto", "none"])
        .default("auto")
        .describe("auto: one transaction, rolled back on any error. none: the code manages transactions; commits stay."),
      ...documentArg,
    }
  );
}
