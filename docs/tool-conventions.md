# Conventions for MCP tools

Clients (Claude Agent SDK) cache the prompt prefix, which starts with the tool definitions.

- Names, descriptions and schemas are constants: no dates, paths of the day, or model contents.
- Tools register in a fixed (file name) order.
- One batch tool with an item list instead of one tool per operation. Short descriptions.
- Results are compact JSON with a stable order (sort by id). No timestamps. Omit empty fields.
- Lists take `limit` (default 50) and `fields`, and report `total`.

Behaviour:

- Metres in and out, relative to project ±0.00. Degrees for angles.
- Optional `document` (expected title). Edits take `dry_run`.
- Edits run through `Batch.Run`: per-item sub-transactions; a rollback never reports success.
- Items may carry a stable `key`; re-running updates instead of duplicating.

Adding a tool:

1. `commandset/Tools/<Name>Command.cs`: derive `ToolCommand`; implement `CommandName` and `Run`.
2. `server/src/tools/<name>.ts`: call `revitTool(...)`; export one `register...` function.
3. Add the command to `command.json`.
