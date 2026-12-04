import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { mkdir, readdir, readFile, writeFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { z } from "zod";
import { callRevit, documentArg, toolError, toolResult } from "../utils/revitTool.js";

// server/saved-scripts: outside build/, so rebuilding keeps them.
const folder = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../../saved-scripts");

interface Script {
  code: string;
  description?: string;
  transactionMode: "auto" | "none";
}

const fileOf = (name: string) => path.join(folder, `${name}.json`);

async function load(name: string): Promise<Script> {
  try {
    return JSON.parse(await readFile(fileOf(name), "utf8"));
  } catch (error) {
    if ((error as NodeJS.ErrnoException).code === "ENOENT") throw new Error(`No saved script '${name}'.`);
    throw error;
  }
}

async function list() {
  const files = await readdir(folder).catch((error: NodeJS.ErrnoException) => {
    if (error.code === "ENOENT") return [] as string[];
    throw error;
  });
  const names = files.filter((f) => f.endsWith(".json")).map((f) => f.slice(0, -5)).sort();
  return Promise.all(names.map(async (name) => ({ name, description: (await load(name)).description })));
}

export function registerSavedScriptTool(server: McpServer) {
  server.tool(
    "saved_script",
    "Keep send_code_to_revit C# on the server: save it once, then run it by name.",
    {
      action: z.enum(["save", "run", "list"]),
      name: z.string().regex(/^[A-Za-z0-9_-]{1,64}$/).optional(),
      code: z.string().optional().describe("save: same form as send_code_to_revit"),
      description: z.string().optional().describe("save: one line, include the parameters"),
      transactionMode: z.enum(["auto", "none"]).optional().describe("save: default auto"),
      parameters: z.array(z.string()).optional().describe("run: the script's parameters"),
      ...documentArg,
    },
    async (args) => {
      try {
        if (args.action === "list") return toolResult(await list());
        if (!args.name) throw new Error("'name' is required.");

        if (args.action === "save") {
          if (!args.code) throw new Error("'code' is required.");
          const script: Script = {
            code: args.code,
            description: args.description,
            transactionMode: args.transactionMode ?? "auto",
          };
          await mkdir(folder, { recursive: true });
          await writeFile(fileOf(args.name), JSON.stringify(script), "utf8");
          return toolResult({ ok: true, saved: args.name });
        }

        const { code, transactionMode } = await load(args.name);
        const response = await callRevit("send_code_to_revit", {
          code,
          parameters: args.parameters ?? [],
          transactionMode,
          document: args.document,
        });
        return toolResult(response);
      } catch (error) {
        return toolError(error);
      }
    }
  );
}
