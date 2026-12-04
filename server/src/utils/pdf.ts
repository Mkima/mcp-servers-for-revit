// Shared PDF helpers. Page coordinates are PDF points from the top-left of the page, y down.
import { readFile } from "node:fs/promises";
import { createRequire } from "node:module";
import path from "node:path";
import { getDocument, OPS } from "pdfjs-dist/legacy/build/pdf.mjs";
import type { PDFPageProxy, PDFDocumentProxy } from "pdfjs-dist/types/src/display/api.js";
import { z } from "zod";

const pdfjsRoot = path.dirname(createRequire(import.meta.url).resolve("pdfjs-dist/package.json"));

export type Pt = [number, number];
export type Box = [number, number, number, number];

export const pdfArgs = {
  path: z.string().describe("PDF file on the server machine"),
  page: z.number().int().min(1).optional(),
  bbox: z.array(z.number()).length(4).optional().describe("[x0,y0,x1,y1]: model m with cal, else page pt"),
  cal: z.array(z.array(z.number()).length(4)).length(2).optional()
    .describe("Two [pageX,pageY,modelX,modelY]: page pt (top-left, y down) to model m"),
};

export async function withPage<T>(
  file: string,
  pageNumber: number,
  use: (page: PDFPageProxy, doc: PDFDocumentProxy) => Promise<T>
): Promise<T> {
  const task = getDocument({
    data: new Uint8Array(await readFile(file)),
    standardFontDataUrl: path.join(pdfjsRoot, "standard_fonts") + "/",
    cMapUrl: path.join(pdfjsRoot, "cmaps") + "/",
    wasmUrl: path.join(pdfjsRoot, "wasm") + "/",
    verbosity: 0,
  });
  try {
    const doc = await task.promise;
    if (pageNumber > doc.numPages) throw new Error(`The PDF has ${doc.numPages} page(s).`);
    return await use(await doc.getPage(pageNumber), doc);
  } finally {
    await task.destroy();
  }
}

/** Maps page points to output coordinates (model metres with cal, else the page points). */
export function transform(cal?: number[][]) {
  if (!cal) {
    const same = (p: Pt): Pt => [p[0], p[1]];
    return { toOut: same, toPage: same, digits: 1, info: { units: "pt" } };
  }
  // Similarity transform as complex numbers: m = a*z + b, with z = u - i*v (model y is up).
  const [[u1, v1, x1, y1], [u2, v2, x2, y2]] = cal;
  const du = u2 - u1, dv = v1 - v2, dx = x2 - x1, dy = y2 - y1;
  const n = du * du + dv * dv;
  if (n === 0 || (dx === 0 && dy === 0)) throw new Error("cal needs two distinct points.");
  const ar = (dx * du + dy * dv) / n, ai = (dy * du - dx * dv) / n;
  const s = ar * ar + ai * ai;
  return {
    toOut: ([u, v]: Pt): Pt => {
      const p = u - u1, q = v1 - v;
      return [x1 + ar * p - ai * q, y1 + ai * p + ar * q];
    },
    toPage: ([x, y]: Pt): Pt => {
      const p = x - x1, q = y - y1;
      return [u1 + (p * ar + q * ai) / s, v1 - (q * ar - p * ai) / s];
    },
    digits: 3,
    info: {
      units: "m",
      m_per_pt: round(Math.sqrt(s), 6),
      rotation_deg: round((Math.atan2(ai, ar) * 180) / Math.PI, 2),
    },
  };
}

export const round = (value: number, digits: number) => Number(value.toFixed(digits));

export function bounds(points: Pt[]): Box {
  const box: Box = [Infinity, Infinity, -Infinity, -Infinity];
  for (const [x, y] of points) {
    box[0] = Math.min(box[0], x);
    box[1] = Math.min(box[1], y);
    box[2] = Math.max(box[2], x);
    box[3] = Math.max(box[3], y);
  }
  return box;
}

export const corners = ([x0, y0, x1, y1]: Box): Pt[] => [[x0, y0], [x1, y0], [x1, y1], [x0, y1]];

export const overlaps = (a: Box, b: Box) => a[0] <= b[2] && a[2] >= b[0] && a[1] <= b[3] && a[3] >= b[1];

export async function layerNames(doc: PDFDocumentProxy): Promise<Map<string, string>> {
  const config: any = await doc.getOptionalContentConfig();
  return new Map([...config].map(([id, group]: [string, any]) => [id, String(group.name)]));
}

export interface Subpath {
  points: Pt[];
  closed: boolean;
  curves: number;
  /** Points on the drawn outline, for circle detection. */
  samples: Pt[];
}

type Matrix = number[];

const multiply = (m: Matrix, n: Matrix): Matrix => [
  m[0] * n[0] + m[2] * n[1],
  m[1] * n[0] + m[3] * n[1],
  m[0] * n[2] + m[2] * n[3],
  m[1] * n[2] + m[3] * n[3],
  m[0] * n[4] + m[2] * n[5] + m[4],
  m[1] * n[4] + m[3] * n[5] + m[5],
];

/** Painted vector subpaths of a page in page points, optionally only from the given layers. */
export async function readPaths(page: PDFPageProxy, doc: PDFDocumentProxy, layers?: string[]): Promise<Subpath[]> {
  const names = layers?.length ? await layerNames(doc) : null;
  const wanted = (props: any): boolean =>
    (props?.id ? [props.id] : props?.ids ?? []).some((id: string) =>
      layers!.some((l) => names!.get(id)?.toLowerCase().includes(l.toLowerCase())));

  const { fnArray, argsArray } = await page.getOperatorList({ annotationMode: 0 });
  const paths: Subpath[] = [];
  const stack: Matrix[] = [];
  const marked: boolean[] = []; // per open marked-content section: is it inside a wanted layer?
  let matrix: Matrix = page.getViewport({ scale: 1 }).transform;

  for (let i = 0; i < fnArray.length; i++) {
    const args = argsArray[i] as any;
    switch (fnArray[i]) {
      case OPS.save: stack.push(matrix); break;
      case OPS.restore: matrix = stack.pop() ?? matrix; break;
      case OPS.transform: matrix = multiply(matrix, args); break;
      case OPS.paintFormXObjectBegin:
        stack.push(matrix);
        if (args[0]) matrix = multiply(matrix, args[0]);
        break;
      case OPS.paintFormXObjectEnd: matrix = stack.pop() ?? matrix; break;
      case OPS.beginMarkedContent:
        marked.push(marked.at(-1) ?? false);
        break;
      case OPS.beginMarkedContentProps:
        marked.push((marked.at(-1) ?? false) || (names !== null && args[0] === "OC" && wanted(args[1])));
        break;
      case OPS.endMarkedContent: marked.pop(); break;
      case OPS.constructPath: {
        const [paint, [data]] = args;
        if (paint === OPS.endPath || !data || (names && !marked.at(-1))) break;
        const filled = paint !== OPS.stroke && paint !== OPS.closeStroke;
        paths.push(...decode(data, matrix, filled));
        break;
      }
    }
  }
  return paths;
}

function decode(data: Float32Array, m: Matrix, filled: boolean): Subpath[] {
  const out: Subpath[] = [];
  let current: Subpath | null = null;
  const point = (i: number): Pt => [
    m[0] * data[i] + m[2] * data[i + 1] + m[4],
    m[1] * data[i] + m[3] * data[i + 1] + m[5],
  ];
  const finish = (closed: boolean) => {
    if (current && current.points.length > 1) {
      const { points } = current;
      const first = points[0], last = points[points.length - 1];
      const meets = Math.hypot(first[0] - last[0], first[1] - last[1]) < 0.05;
      if (meets) points.pop();
      current.closed = (closed || meets || filled) && points.length > 2;
      out.push(current);
    }
    current = null;
  };

  // Operators are pdf.js DrawOPS: 0 move, 1 line, 2 cubic, 3 quadratic, 4 close.
  for (let i = 0; i < data.length;) {
    const op = data[i++];
    if (op === 0) {
      finish(false);
      const start = point(i);
      current = { points: [start], closed: false, curves: 0, samples: [start] };
      i += 2;
    } else if (op === 4) {
      const start: Pt | undefined = (current as Subpath | null)?.points[0];
      finish(true);
      if (start) current = { points: [start], closed: false, curves: 0, samples: [start] };
    } else if (current) {
      if (op === 1) {
        const end = point(i);
        current.points.push(end);
        current.samples.push(end);
        i += 2;
      } else {
        const from: Pt = current.points[current.points.length - 1];
        const c1 = point(i);
        const c2 = op === 2 ? point(i + 2) : c1;
        const end = point(op === 2 ? i + 4 : i + 2);
        i += op === 2 ? 6 : 4;
        // Flatten to four chords.
        for (const t of [0.25, 0.5, 0.75, 1]) {
          const u = 1 - t;
          const at = (k: 0 | 1) =>
            u * u * u * from[k] + 3 * u * u * t * c1[k] + 3 * u * t * t * c2[k] + t * t * t * end[k];
          const p: Pt = [at(0), at(1)];
          current.points.push(p);
          if (t === 0.5 || t === 1) current.samples.push(p);
        }
        current.curves++;
      }
    } else {
      i += op === 1 ? 2 : op === 2 ? 6 : 4;
    }
  }
  finish(false);
  return out;
}

/** Centre and radius when a closed subpath is a circle (bezier or fine polygon). */
export function asCircle({ closed, curves, samples, points }: Subpath): { centre: Pt; radius: number } | null {
  if (!closed || (curves < 3 && points.length < 12)) return null;
  const [x0, y0, x1, y1] = bounds(samples);
  const centre: Pt = [(x0 + x1) / 2, (y0 + y1) / 2];
  const radii = samples.map(([x, y]) => Math.hypot(x - centre[0], y - centre[1]));
  const radius = radii.reduce((a, b) => a + b, 0) / radii.length;
  return radius > 0 && radii.every((r) => Math.abs(r - radius) <= radius * 0.03) ? { centre, radius } : null;
}

/** Text runs with their start point (baseline) and height in page points. */
export async function readText(page: PDFPageProxy): Promise<{ at: Pt; height: number; text: string }[]> {
  const m = page.getViewport({ scale: 1 }).transform;
  const content = await page.getTextContent();
  return content.items.flatMap((item: any) => {
    const text = item.str?.trim();
    if (!text) return [];
    const [, , , , x, y] = item.transform;
    const at: Pt = [m[0] * x + m[2] * y + m[4], m[1] * x + m[3] * y + m[5]];
    return [{ at, height: item.height, text }];
  });
}
