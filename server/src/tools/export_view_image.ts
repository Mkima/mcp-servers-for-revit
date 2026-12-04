import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { createCanvas, loadImage } from "@napi-rs/canvas";
import { readFile, rm } from "node:fs/promises";
import path from "node:path";
import { z } from "zod";
import { callRevit, documentArg, toolError, toolResult } from "../utils/revitTool.js";

/** Revit sizes the width only: shrink tall images so the longer side stays within px. */
export async function fitImage(png: Buffer, px: number) {
  const image = await loadImage(png);
  const scale = px / Math.max(image.width, image.height);
  if (scale >= 1) return { png, size: [image.width, image.height] };
  const canvas = createCanvas(Math.round(image.width * scale), Math.round(image.height * scale));
  canvas.getContext("2d").drawImage(image, 0, 0, canvas.width, canvas.height);
  return { png: canvas.toBuffer("image/png"), size: [canvas.width, canvas.height] };
}

export function registerExportViewImageTool(server: McpServer) {
  server.tool(
    "export_view_image",
    "Image of a Revit view, or a temporary 3D view. The model is not changed.",
    {
      view: z.string().optional().describe("View name or id, or '3d'; default active view"),
      bbox: z.array(z.number()).min(4).max(6).optional()
        .describe("Plan crop or 3D section box: [x0,y0,x1,y1] or [x0,y0,z0,x1,y1,z1]"),
      from: z.enum(["sw", "se", "ne", "nw", "top"]).optional().describe("3D camera, default sw"),
      px: z.number().int().min(200).max(1568).optional().describe("Longer side, default 1200"),
      ...documentArg,
    },
    async (args) => {
      try {
        const px = args.px ?? 1200;
        // This server runs on the Revit machine, so the exported file is local.
        const result = await callRevit("export_view_image", { ...args, px });
        if (!result?.file) return toolResult(result);
        try {
          const { png, size } = await fitImage(await readFile(result.file), px);
          return {
            content: [
              { type: "image" as const, data: png.toString("base64"), mimeType: "image/png" },
              { type: "text" as const, text: JSON.stringify({ view: result.view, size }) },
            ],
          };
        } finally {
          await rm(path.dirname(result.file), { recursive: true, force: true });
        }
      } catch (error) {
        return toolError(error);
      }
    }
  );
}
