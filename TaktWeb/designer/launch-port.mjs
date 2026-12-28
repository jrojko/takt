import { pathToFileURL } from "node:url";
import { setLanguage, tr } from "./src/i18n.js";

export function readPort(args, { ephemeral = false } = {}) {
  const index = args.indexOf("--port");
  if (index < 0) return 8766;
  const raw = args[index + 1];
  if (args.indexOf("--port", index + 1) >= 0 || !/^[0-9]+$/.test(raw ?? ""))
    throw new Error(tr("--port requires exactly one port number."));
  const port = Number(raw);
  if (!Number.isInteger(port) || port < (ephemeral ? 0 : 1) || port > 65535)
    throw new Error(tr("--port must be in the allowed range."));
  return port;
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  setLanguage(process.env.TAKT_DESIGNER_LANGUAGE);
  try {
    console.log(readPort(process.argv.slice(2)));
  } catch (error) {
    console.error(error.message);
    process.exitCode = 1;
  }
}
