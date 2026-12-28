import * as vscode from "vscode";
import { settingId } from "./ids";
import type { setting } from "./ids";

/** An expected problem with a message for the user, optionally with the setting that solves it. */
export class UserError extends Error {
  constructor(message: string, readonly solution?: keyof typeof setting) { super(message); this.name = "UserError"; }
}

export const errorText = (error: unknown): string => error instanceof Error ? error.message : String(error);

/** Shows the error once, with a button that opens the setting when one can solve it. */
export async function showError(error: unknown): Promise<void> {
  const solution = error instanceof UserError ? error.solution : undefined;
  const open = vscode.l10n.t("Open Settings");
  const choice = await vscode.window.showErrorMessage(errorText(error), ...(solution ? [open] : []));
  if (choice === open && solution) await vscode.commands.executeCommand("workbench.action.openSettings", settingId(solution));
}
