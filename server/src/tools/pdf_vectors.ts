import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { toolError, toolResult } from "../utils/revitTool.js";
import {
  asCircle, bounds, Box, corners, overlaps, pdfArgs, Pt, readPaths, readText, round, transform, withPage,
} from "../utils/pdf.js";

const kinds = ["lines", "closed", "circles", "text"] as const;

export async function pdfVectors(args: {
  path: string; page?: number; bbox?: number[]; cal?: number[][];
  layers?: string[]; fields?: readonly (typeof kinds)[number][]; min_size?: number; limit?: number;
}) {
  const t = transform(args.cal);
  const wanted = args.fields?.length ? args.fields : kinds;
  const limit = args.limit ?? 50;
  const minSize = args.min_size ?? (args.cal ? 0.05 : 2);
  const area = args.bbox ? bounds(corners(args.bbox as Box)) : null;
  const inside = (points: Pt[]) => !area || overlaps(bounds(points), area);
  const fix = (p: Pt): Pt => [round(p[0], t.digits), round(p[1], t.digits)];

  return withPage(args.path, args.page ?? 1, async (page, doc) => {
    // Keyed by the rounded geometry, which drops shapes drawn twice.
    const lines = new Map<string, { size: number; row: number[] }>();
    const closed = new Map<string, { size: number; row: Pt[] }>();
    const circles = new Map<string, { size: number; row: number[] }>();

    for (const path of await readPaths(page, doc, args.layers)) {
      const circle = asCircle(path);
      if (circle) {
        const centre = t.toOut(circle.centre);
        const edge = t.toOut([circle.centre[0] + circle.radius, circle.centre[1]]);
        const radius = Math.hypot(edge[0] - centre[0], edge[1] - centre[1]);
        const row = [...fix(centre), round(radius, t.digits)];
        if (2 * radius >= minSize && inside([[centre[0] - radius, centre[1] - radius], [centre[0] + radius, centre[1] + radius]]))
          circles.set(row.join(), { size: radius, row });
        continue;
      }

      const points = path.points.map(t.toOut);
      if (path.closed) {
        const box = bounds(points);
        const size = (box[2] - box[0]) * (box[3] - box[1]);
        if (Math.max(box[2] - box[0], box[3] - box[1]) >= minSize && inside(points)) {
          const row = points.map(fix);
          closed.set(row.join(";"), { size, row });
        }
        continue;
      }

      for (let i = 1; i < points.length; i++) {
        const [a, b] = [points[i - 1], points[i]];
        const size = Math.hypot(b[0] - a[0], b[1] - a[1]);
        if (size < minSize || !inside([a, b])) continue;
        const [p, q] = [fix(a), fix(b)].sort((m, n) => m[0] - n[0] || m[1] - n[1]);
        lines.set(`${p};${q}`, { size, row: [...p, ...q] });
      }
    }

    const result: Record<string, unknown> = { ...t.info };
    const total: Record<string, number> = {};
    const largest = <T>(map: Map<string, { size: number; row: T }>) =>
      [...map].sort(([ka, a], [kb, b]) => b.size - a.size || ka.localeCompare(kb)).slice(0, limit).map(([, v]) => v.row);
    const add = (kind: (typeof kinds)[number], count: number, rows: () => unknown[]) => {
      if (!wanted.includes(kind) || count === 0) return;
      total[kind] = count;
      result[kind] = rows();
    };

    add("lines", lines.size, () => largest(lines));
    add("closed", closed.size, () => largest(closed));
    add("circles", circles.size, () => largest(circles));
    if (wanted.includes("text")) {
      const texts = (await readText(page))
        .sort((a, b) => a.at[1] - b.at[1] || a.at[0] - b.at[0])
        .map((item) => ({ at: t.toOut(item.at), text: item.text }))
        .filter((item) => inside([item.at]));
      add("text", texts.length, () => texts.slice(0, limit).map((item) => [...fix(item.at), item.text]));
    }
    return { ...result, total };
  });
}

export function registerPdfVectorsTool(server: McpServer) {
  server.tool(
    "pdf_vectors",
    "Vector geometry of a PDF page: lines [x1,y1,x2,y2], closed outlines, circles [x,y,r], text [x,y,s]; largest first. " +
      "Model metres with cal, else page points.",
    {
      ...pdfArgs,
      layers: z.array(z.string()).optional().describe("Layer name substrings (geometry only)"),
      fields: z.array(z.enum(kinds)).optional(),
      min_size: z.number().optional().describe("Default 0.05 m or 2 pt"),
      limit: z.number().int().positive().optional().describe("Per kind, default 50"),
    },
    async (args) => {
      try {
        return toolResult(await pdfVectors(args));
      } catch (error) {
        return toolError(error);
      }
    }
  );
}
