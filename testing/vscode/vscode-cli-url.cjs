const { registerHooks } = require("node:module");
const path = require("node:path");
const { pathToFileURL } = require("node:url");

if (registerHooks) {
  const cliProcess = pathToFileURL(path.join(path.dirname(process.argv[1]), "vs/code/node/cliProcessMain.js")).href;
  const requestUrl = pathToFileURL(path.join(__dirname, "vscode-request-url.mjs")).href;

  // VS Code's Node CLI still imports the deprecated parser. Limit the replacement to that bundle.
  registerHooks({
    resolve(specifier, context, nextResolve) {
      if (context.parentURL === cliProcess && (specifier === "url" || specifier === "node:url")) {
        return nextResolve(requestUrl, context);
      }
      return nextResolve(specifier, context);
    },
  });
}
