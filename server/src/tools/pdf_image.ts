import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { createCanvas, SKRSContext2D } from "@napi-rs/canvas";
import { z } from "zod";
import { toolError } from "../utils/revitTool.js";
import {
  bounds, Box, corners, layerNames, pdfArgs, Pt, readPaths, readText, round, transform, withPage,
} from "../utils/pdf.js";

const CELL = 8; // pt

/** Candidate drawings on a sheet: clusters of touching linework, labelled by their largest text. */
function findViews(boxes: Box[], texts: Awaited<ReturnType<typeof readText>>, width: number, height: number) {
  const cells = new Map<string, number>(); // "i,j" -> number of paths starting there
  for (const [x0, y0, x1, y1] of boxes) {
    if (x1 - x0 > width * 0.6 || y1 - y0 > height * 0.6) continue; // sheet frames
    for (let i = Math.floor(x0 / CELL); i <= Math.floor(x1 / CELL); i++)
      for (let j = Math.floor(y0 / CELL); j <= Math.floor(y1 / CELL); j++) {
        const first = i === Math.floor(x0 / CELL) && j === Math.floor(y0 / CELL);
        cells.set(`${i},${j}`, (cells.get(`${i},${j}`) ?? 0) + (first ? 1 : 0));
      }
  }

  const views: { bbox_pt: Box; paths: number; title?: string }[] = [];
  while (cells.size) {
    const queue = [cells.keys().next().value!];
    const points: Pt[] = [];
    let paths = 0;
    const take = (key: string) => {
      paths += cells.get(key)!;
      cells.delete(key);
    };
    take(queue[0]);
    while (queue.length) {
      const [i, j] = queue.pop()!.split(",").map(Number);
      points.push([i * CELL, j * CELL], [(i + 1) * CELL, (j + 1) * CELL]);
      for (let di = -2; di <= 2; di++)
        for (let dj = -2; dj <= 2; dj++) {
          const next = `${i + di},${j + dj}`;
          if (!cells.has(next)) continue;
          take(next);
          queue.push(next);
        }
    }
    const box = bounds(points).map(Math.round) as Box;
    if (paths >= 10) views.push({ bbox_pt: box, paths });
  }

  views.sort((a, b) => b.paths - a.paths);
  return views.slice(0, 12).map((view) => {
    const [x0, y0, x1, y1] = view.bbox_pt;
    const title = texts
      .filter(({ at: [x, y] }) => x >= x0 - 30 && x <= x1 + 30 && y >= y0 - 30 && y <= y1 + 30)
      .sort((a, b) => b.height - a.height)[0]?.text;
    return title ? { ...view, title } : view;
  });
}

function drawGrid(ctx: SKRSContext2D, area: Box, toPixel: (p: Pt) => Pt) {
  const span = Math.max(area[2] - area[0], area[3] - area[1]);
  const magnitude = 10 ** Math.floor(Math.log10(span / 8));
  const step = [1, 2, 5, 10].map((f) => f * magnitude).find((s) => span / s <= 10)!;
  const digits = Math.max(0, -Math.floor(Math.log10(step)));

  ctx.lineWidth = 1;
  ctx.font = "12px Arial, sans-serif";
  ctx.textBaseline = "top";
  for (const axis of [0, 1]) {
    for (let k = Math.ceil(area[axis] / step); k * step <= area[axis + 2]; k++) {
      const value = k * step;
      const from = toPixel(axis === 0 ? [value, area[1]] : [area[0], value]);
      const to = toPixel(axis === 0 ? [value, area[3]] : [area[2], value]);
      ctx.strokeStyle = "rgba(0,110,255,0.45)";
      ctx.beginPath();
      ctx.moveTo(...from);
      ctx.lineTo(...to);
      ctx.stroke();

      // Label at the top or left end of the line (which one depends on the calibration's rotation).
      const along = Math.abs(to[0] - from[0]) > Math.abs(to[1] - from[1]) ? 0 : 1;
      const end = from[along] < to[along] ? from : to;
      const label = `${axis === 0 ? "x" : "y"}${value.toFixed(digits)}`;
      const x = Math.max(1, end[0] + 2), y = Math.max(1, end[1] + 2);
      ctx.fillStyle = "rgba(255,255,255,0.85)";
      ctx.fillRect(x - 1, y - 1, ctx.measureText(label).width + 2, 14);
      ctx.fillStyle = "#0050c0";
      ctx.fillText(label, x, y);
    }
  }
  return round(step, digits);
}

export async function pdfImage(args: { path: string; page?: number; bbox?: number[]; cal?: number[][]; px?: number }) {
  const t = transform(args.cal);
  const pageNumber = args.page ?? 1;

  return withPage(args.path, pageNumber, async (page, doc) => {
    const base = page.getViewport({ scale: 1 });
    const size: Box = [0, 0, base.width, base.height];
    const area = bounds(args.bbox ? corners(args.bbox as Box) : corners(size).map(t.toOut));
    const crop = args.bbox ? bounds(corners(area).map(t.toPage)) : size;
    const [cw, ch] = [crop[2] - crop[0], crop[3] - crop[1]];
    if (!(cw > 0 && ch > 0)) throw new Error("bbox is empty.");

    const scale = (args.px ?? 1200) / Math.max(cw, ch);
    const canvas = createCanvas(Math.max(1, Math.round(cw * scale)), Math.max(1, Math.round(ch * scale)));
    const ctx = canvas.getContext("2d");
    ctx.fillStyle = "white";
    ctx.fillRect(0, 0, canvas.width, canvas.height);
    const viewport = page.getViewport({ scale, offsetX: -crop[0] * scale, offsetY: -crop[1] * scale });
    await page.render({ canvas: canvas as any, canvasContext: ctx as any, viewport }).promise;

    const grid = drawGrid(ctx, area, (p) => {
      const [u, v] = t.toPage(p);
      return [(u - crop[0]) * scale, (v - crop[1]) * scale];
    });

    const info: Record<string, unknown> = {
      ...t.info,
      grid,
      bbox: area.map((v) => round(v, t.digits)),
      pages: doc.numPages,
      page: pageNumber,
      size_pt: [round(base.width, 1), round(base.height, 1)],
    };
    if (!args.bbox) {
      // The sheet index: layers and candidate drawings.
      const layers = [...(await layerNames(doc)).values()].sort();
      if (layers.length) info.layers = layers;
      const boxes = (await readPaths(page, doc)).map((p) => bounds(p.points));
      info.views = findViews(boxes, await readText(page), base.width, base.height);
    }
    return { png: canvas.toBuffer("image/png"), info };
  });
}

export function registerPdfImageTool(server: McpServer) {
  server.tool(
    "pdf_image",
    "Render a PDF page or crop with a labelled coordinate grid (model metres with cal, else page points). " +
      "Without bbox also returns the sheet index: pages, layers, drawing regions.",
    {
      ...pdfArgs,
      px: z.number().int().min(200).max(1568).optional().describe("Longer side, default 1200"),
    },
    async (args) => {
      try {
        const { png, info } = await pdfImage(args);
        return {
          content: [
            { type: "image" as const, data: png.toString("base64"), mimeType: "image/png" },
            { type: "text" as const, text: JSON.stringify(info) },
          ],
        };
      } catch (error) {
        return toolError(error);
      }
    }
  );
}
