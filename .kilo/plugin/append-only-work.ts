import fs from "node:fs";
import path from "node:path";

const isWorkFile = (filePath: unknown, worktree: string): boolean => {
  if (typeof filePath !== "string" || !filePath.endsWith(".md")) return false;
  const workDir = path.resolve(worktree, ".kilo", "work");
  const resolved = path.resolve(worktree, filePath);
  return resolved.startsWith(workDir + path.sep);
};

const AppendOnlyWork = async ({ worktree }: { worktree: string }) => ({
  "tool.execute.before": async (
    input: { tool: string },
    output: { args?: Record<string, unknown> }
  ) => {
    const args = output.args ?? {};

    if (input.tool === "write" && isWorkFile(args.filePath, worktree)) {
      const resolved = path.resolve(worktree, String(args.filePath));
      if (fs.existsSync(resolved)) {
        throw new Error(
          "APPEND-ONLY POLICY: Do not overwrite existing files in .kilo/work/ with `write`. Use `edit` to append new lines."
        );
      }
    }

    if (input.tool === "edit" && isWorkFile(args.filePath, worktree)) {
      const oldStr = String(args.oldString ?? "");
      const newStr = String(args.newString ?? "");

      if (oldStr.length > 0 && !newStr.includes(oldStr)) {
        throw new Error(
          "APPEND-ONLY POLICY: Deleting or altering existing text in .kilo/work/ is blocked. Keep `oldString` verbatim in `newString` and only append new lines."
        );
      }
    }

    if (input.tool === "bash") {
      const cmd = String(args.command ?? "");
      const touchesWork = /\.kilo\/work\b/.test(cmd);
      const destructive =
        /\b(rm|mv|truncate|sed\s+-i|perl\s+-i|git\s+checkout|git\s+restore)\b|[>]{1,2}\s*\.kilo\/work/.test(
          cmd
        );

      if (touchesWork && destructive) {
        throw new Error(
          "APPEND-ONLY POLICY: Shell commands that delete, redirect over, or modify .kilo/work/ files are blocked."
        );
      }
    }
  },
});

export default {
  id: "append-only-work",
  server: AppendOnlyWork,
};
