import { URL, urlToHttpOptions } from "node:url";

export * from "node:url";
export { default } from "node:url";

// VS Code's request and proxy code reads these fields from the legacy result.
export function parse(input) {
  const url = new URL(input);
  const { auth, hostname, path } = urlToHttpOptions(url);
  return { protocol: url.protocol, hostname, port: url.port, auth, path };
}
