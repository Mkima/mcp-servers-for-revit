import { z } from "zod";
import { documentArg } from "./revitTool.js";

/** Arguments shared by the list tools, next to their own filters. */
export const listArgs = {
  name_contains: z.string().optional(),
  limit: z.number().int().positive().optional().describe("Default 50"),
  fields: z.array(z.string()).optional(),
  summary_only: z.boolean().optional().describe("Counts only"),
  ...documentArg,
};

export const categoriesArg = z
  .array(z.string())
  .optional()
  .describe("Category names or OST_ names");
