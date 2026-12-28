// The host puts the translations of the display language into the page. The English text is the key.
const element = typeof document === "undefined" ? null : document.getElementById("l10n");
const texts: Record<string, string> = element ? JSON.parse(element.textContent || "{}") : {};

/** Translates `message` and fills in {0}, {1}, …, like vscode.l10n.t. */
export function t(message: string, ...values: Array<string | number>): string {
  return (texts[message] ?? message).replace(/\{(\d+)\}/g, (all, index) => String(values[Number(index)] ?? all));
}
