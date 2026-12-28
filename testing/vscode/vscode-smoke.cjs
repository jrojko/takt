// Runs the extension in the installed VS Code, each case in a new profile. Several cases run at the same time.
//   node testing/vscode/vscode-smoke.cjs [--install] [case …]
// --install tests the .vsix package instead of the sources (run npm run package first).
const { cpSync, existsSync, mkdirSync, mkdtempSync, openSync, closeSync, readFileSync, readdirSync, statSync, writeFileSync } = require("node:fs");
const { cpus, tmpdir } = require("node:os");
const path = require("node:path");
const { spawn, spawnSync } = require("node:child_process");

const root = path.resolve(__dirname, "../..");
const source = path.join(root, "TaktWorkbench");
const manifest = require(path.join(source, "package.json"));
const code = process.env.VSCODE_EXECUTABLE || [[process.env.LOCALAPPDATA, "Programs", "Microsoft VS Code", "Code.exe"], [process.env.ProgramFiles, "Microsoft VS Code", "Code.exe"]]
  .filter(parts => parts[0]).map(parts => path.join(...parts)).find(existsSync);
if (!code) throw new Error("Set VSCODE_EXECUTABLE to the full path to VS Code.");
const compiler = path.join(root, "TaktCompiler", "src", "Takt.Cli", "bin", "Debug", "net10.0", "takt.exe");
if (!existsSync(compiler)) throw new Error("Run dotnet build TaktCompiler/Takt.slnx before the host tests.");

const profiles = mkdtempSync(path.join(tmpdir(), "takt-workbench-"));
const install = process.argv.includes("--install");
const only = process.argv.slice(2).filter(argument => !argument.startsWith("--"));
const examples = path.join(root, "examples", "vscode");
const fixtures = path.join(source, "test", "fixtures");
const copy = (from, to) => cpSync(from, to, { recursive: true, filter: file => !["out", "K_group_bom.mpr"].includes(path.basename(file)) });

/** Each case prepares its files in `work` and returns what to open. The longest is the first. */
const cases = {
  takt: { compiler, open: work => { copy(path.join(examples, "TaktToggle"), path.join(work, "Takt sample")); return path.join(work, "Takt sample"); } },
  editing: { compiler, open: work => { writeFileSync(path.join(work, "Editing.taktproj"), '{"sources":["Main.takt","Types.takt"]}'); return work; } },
  // A Mosaic project on a computer without Takt: neither the setting nor PATH gives a compiler.
  mosaic: { open: work => { copy(fixtures, work); return work; } },
  both: {
    compiler,
    open: work => {
      copy(fixtures, path.join(work, "mosaic"));
      copy(path.join(examples, "TaktToggle"), path.join(work, "takt"));
      mkdirSync(path.join(work, "alone"));
      writeFileSync(path.join(work, "alone", "Alone.takt"), "program Alone { void Takt() {} }");
      writeFileSync(path.join(work, "alone", "Alone.taktproj"), '{"sources":["Alone.takt"]}');
      writeFileSync(path.join(work, "all.code-workspace"), JSON.stringify({ folders: [{ path: "mosaic" }, { path: "takt" }, { path: "alone" }] }));
      return path.join(work, "all.code-workspace");
    },
  },
  folder: {
    compiler,
    open: work => {
      const group = path.join(work, "FolderGroup");
      for (const project of ["K_E1_CAI", "K_C1_MIX"]) copy(path.join(fixtures, project), path.join(group, project));
      writeFileSync(`${group}.mpr`, "[ProjectGroup]\r\n*K_C1_MIX\\K_C1_MIX.plc\r\nK_E1_CAI\\K_E1_CAI.plc\r\n");
      const opened = path.join(group, "K_E1_CAI");
      writeFileSync(path.join(opened, "Folder.taktproj"), '{"sources":["Folder.takt"],"target":"K"}');
      writeFileSync(path.join(opened, "Folder.takt"), "program Folder { void Takt() {} }");
      return opened;
    },
  },
  czech: { locale: "cs", open: work => { copy(fixtures, work); return work; } },
};

/**
 * Cases with a real Mosaic. They run only when named, one after another, and need TAKT_TEST_MOSAIC (the Application folder of
 * a Mosaic for tests) and MOSAIC_TEST_WORK (a folder allowed in hooks.allowedRoots). Close Mosaic before them.
 */
const taktInHook = (file, sourceFolder) => {
  const configuration = JSON.parse(readFileSync(file, "utf8"));
  for (const hook of configuration.hooks.beforeCompile) hook.run = path.resolve(sourceFolder, hook.run);
  writeFileSync(file, JSON.stringify(configuration, null, 2));
};
/** The sources of TaktToggle in the CP-1001 project of the Mosaic templates (testing/README.md). */
const cp1001 = (work, settings) => {
  const templates = process.env.TAKT_MOSAIC_TEMPLATES;
  if (!templates) throw new Error("Set TAKT_MOSAIC_TEMPLATES to the folder with L_group.mpr.");
  const project = path.join(work, "L_group", "L_APP");
  copy(path.join(templates, "L_group.mpr"), path.join(work, "L_group.mpr"));
  copy(path.join(templates, "L_group"), path.join(work, "L_group"));
  const sample = path.join(examples, "TaktToggle");
  for (const name of ["TaktToggle.takt", "Toggle.takt"]) copy(path.join(sample, "TaktToggle", "TaktToggle", name), path.join(project, name));
  writeFileSync(path.join(work, "L_APP.taktproj"), JSON.stringify({ name: "L_APP", target: "L", sources: ["L_group/L_APP/*.takt"], output: "L_group/L_APP/out" }));
  const configuration = path.join(work, "takt.automation.json");
  copy(path.join(sample, "takt.automation.json"), configuration);
  writeFileSync(configuration, readFileSync(configuration, "utf8").replaceAll('"TaktToggle"', '"L_APP"').replace("TaktToggle.taktproj", "L_APP.taktproj"));
  taktInHook(configuration, path.join(sample, "TaktToggle"));
  const edit = (name, changes) => {
    const file = path.join(project, name);
    let text = readFileSync(file, "latin1");
    for (const [from, to] of changes) {
      if (!from.test(text)) throw new Error(`${file} has no ${from}.`);
      text = text.replace(from, to);
    }
    writeFileSync(file, text, "latin1");
  };
  edit("L_APP.mak", [[/#uselib .*\r?\n/, ""], [/#usefile "app\.mos"/, '#usefile "TaktToggle.takt"\r\n#usefile "Toggle.takt"']]);
  edit("L_APP.PLC", Object.entries(settings).map(([key, value]) => [new RegExp(`^${key}=.*?(?=\\r?$)`, "m"), `${key}=${value}`]));
  return work;
};
const live = {
  "simulator-k": { counter: "DemoCount", edit: "cycles + 1=>cycles + MissingIdentifier", open: work => { copy(path.join(examples, "Simulation"), work); return work; } },
  "foxtrot-2": { missingAutomation: true, edit: "cycles + 1=>cycles + MissingIdentifier", open: work => {
    const project = path.join(work, "Simulation", "Simulation");
    copy(path.join(examples, "Simulation", "Simulation", "Simulation"), project);
    writeFileSync(path.join(work, "Simulation.mpr"), "[ProjectGroup]\r\n*Simulation\\Simulation.plc\r\n");
    const created = spawnSync("powershell", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", path.join(root, "testing", "simulator", "New-TestProject.ps1"),
      "-Dir", project, "-Name", "Simulation", "-Sources", "lib.ST", "-Mcf", readFileSync(path.join(project, "Simulation.mcf"), "latin1")], { stdio: "inherit", timeout: 60_000 });
    if (created.status !== 0) throw new Error("New-TestProject.ps1 failed.");
    return work;
  } },
  "simulator-takt": {
    counter: "G_DemoCycles", edit: "toggle.Takt(button)=>toggle.Missing(button)",
    open: work => { copy(path.join(examples, "TaktToggle"), work); taktInHook(path.join(work, "takt.automation.json"), path.join(examples, "TaktToggle", "TaktToggle")); return work; },
  },
  plc: { edit: "toggle.Takt(button)=>toggle.Missing(button)", open: work => {
    if (!process.env.TAKT_TEST_PLC) throw new Error("Set TAKT_TEST_PLC to the address of a dedicated CP-1001.");
    cp1001(work, { connection: 2, mosaicplc: 0, ipaddr: `"${process.env.TAKT_TEST_PLC}"`, udpport: 61682 });
    // Only the user turns the communication with a PLC on, here in the role of the user the helper for the Mosaic window.
    const opened = spawnSync("python", [path.join(root, "testing", "mosaic-auto", "mosaic_auto.py"), "--exe", path.join(process.env.TAKT_TEST_MOSAIC, "Mosaic.exe"),
      "--group", path.join(work, "L_group.mpr"), "--project", "L_APP", "--no-build"], { stdio: "inherit", timeout: 120_000 });
    if (opened.status !== 0) throw new Error("mosaic_auto.py did not open the project.");
    return work;
  } },
};

function run(label, args, data, { cli = false, env = {}, timeout = 120_000 } = {}) {
  const command = [];
  if (cli) {
    const folder = path.dirname(code);
    const entries = [folder, ...readdirSync(folder, { withFileTypes: true }).filter(entry => entry.isDirectory()).map(entry => path.join(folder, entry.name))]
      .map(directory => path.join(directory, "resources", "app", "out", "cli.js")).filter(existsSync).sort((a, b) => statSync(b).mtimeMs - statSync(a).mtimeMs);
    if (!entries.length) throw new Error(`VS Code CLI entry not found under ${folder}.`);
    if (args.includes("--install-extension")) command.push("--require", path.join(__dirname, "vscode-cli-url.cjs"));
    command.push(entries[0]);
  }
  const environment = { ...process.env, ...env };
  delete environment.ELECTRON_RUN_AS_NODE;
  delete environment.VSCODE_IPC_HOOK_CLI;
  if (cli) environment.ELECTRON_RUN_AS_NODE = "1";
  const logfile = path.join(data, `${label}.log`);
  const log = openSync(logfile, "w");
  return new Promise((resolve, reject) => {
    const child = spawn(code, [...command, "--user-data-dir", data, "--extensions-dir", path.join(data, "extensions"), ...args],
      { env: environment, stdio: ["ignore", log, log], timeout });
    child.on("error", reject);
    child.on("close", status => {
      closeSync(log);
      const text = readFileSync(logfile, "utf8");
      if (status === 0) resolve(text);
      else reject(new Error(`${label} failed (${status}). Log: ${logfile}\n${text.split(/\r?\n/).filter(line => !/^\[(AgentHost|ChatModel|CloudSand|RemoteAg|AccountPol)/.test(line)).join("\n").slice(-3500)}`));
    });
  });
}

/** VS Code shows another language only with a language pack. This one has no texts of its own. */
function addLanguagePack(data, locale) {
  const pack = path.join(data, "extensions", `test.language-pack-${locale}-1.0.0`);
  mkdirSync(path.join(pack, "translations"), { recursive: true });
  const translation = path.join(pack, "translations", "main.i18n.json");
  writeFileSync(translation, JSON.stringify({ version: "1.0.0", contents: {} }));
  writeFileSync(path.join(pack, "package.json"), JSON.stringify({
    name: `language-pack-${locale}`, publisher: "test", version: "1.0.0", engines: { vscode: "*" },
    contributes: { localizations: [{ languageId: locale, languageName: locale, localizedLanguageName: locale, translations: [{ id: "vscode", path: "./translations/main.i18n.json" }] }] },
  }));
  writeFileSync(path.join(data, "languagepacks.json"), JSON.stringify({
    [locale]: { hash: "test", extensions: [{ extensionIdentifier: { id: `test.language-pack-${locale}` }, version: "1.0.0" }], translations: { vscode: translation }, label: locale },
  }));
}

async function runCase(name) {
  const definition = cases[name] ?? live[name];
  const mosaic = live[name] && process.env.TAKT_TEST_MOSAIC;
  if (live[name] && !(mosaic && process.env.MOSAIC_TEST_WORK)) throw new Error("Set TAKT_TEST_MOSAIC and MOSAIC_TEST_WORK.");
  const data = path.join(profiles, name);
  mkdirSync(path.join(data, "User"), { recursive: true });
  const work = mosaic ? mkdtempSync(path.join(process.env.MOSAIC_TEST_WORK, `workbench-${name}-`)) : path.join(data, "work");
  mkdirSync(work, { recursive: true });
  writeFileSync(path.join(data, "User", "settings.json"), JSON.stringify({
    "security.workspace.trust.enabled": false, "telemetry.telemetryLevel": "off", "workbench.startupEditor": "none",
    "chat.disableAIFeatures": true, "git.enabled": false, "extensions.autoCheckUpdates": false,
    // Tests must not touch the Mosaic of this computer.
    ...(mosaic ? { "taktWorkbench.mosaic.path": mosaic, ...(process.env.TAKT_TEST_AUTOMATION && { "taktWorkbench.automation.path": process.env.TAKT_TEST_AUTOMATION }), ...(definition.missingAutomation && { "taktWorkbench.automation.path": path.join(data, "missing", "TaktAutomation.exe") }) }
      : { "taktWorkbench.automation.path": path.join(data, "missing", "TaktAutomation.exe"), "taktWorkbench.mosaic.path": path.join(data, "missing") }),
    ...(definition.compiler ? { "taktWorkbench.takt.compilerPath": definition.compiler } : {}),
  }));
  const args = ["--disable-gpu", "--skip-welcome", "--skip-release-notes", "--disable-updates"];
  let development = source;
  if (install) {
    const vsix = path.join(source, `${manifest.name}-${manifest.version}.vsix`);
    if (!existsSync(vsix)) throw new Error(`Run npm run package first: ${vsix}`);
    await run("install", ["--install-extension", vsix, "--force"], data, { cli: true });
    const listed = await run("list", ["--list-extensions", "--show-versions"], data, { cli: true });
    const entry = `${manifest.publisher}.${manifest.name}@${manifest.version}`;
    if (!listed.split(/\r?\n/).includes(entry)) throw new Error(`VS Code did not list ${entry}. Logs: ${data}`);
    // Tests start only with an extension under development; this one is empty.
    development = path.join(data, "empty");
    mkdirSync(development);
    writeFileSync(path.join(development, "package.json"), JSON.stringify({ name: "empty", publisher: "test", version: "0.0.1", engines: { vscode: "*" } }));
  }
  if (definition.locale) { addLanguagePack(data, definition.locale); args.push(`--locale=${definition.locale}`); }
  const started = Date.now();
  const environment = { WORKBENCH_CASE: name, WORKBENCH_BREAK: definition.edit, WORKBENCH_COUNTER: definition.counter, WORKBENCH_LEXICAL: path.join(fixtures, "lexical.takt"), PATH: process.env.PATH.split(path.delimiter).filter(folder => !existsSync(path.join(folder, "takt.exe"))).join(path.delimiter) };
  const log = await run(name, [...args, `--extensionDevelopmentPath=${development}`, `--extensionTestsPath=${path.join(source, "out", "test", "host", `${mosaic ? "live" : name}.js`)}`, definition.open(work)], data, { env: environment, timeout: mosaic ? 900_000 : 120_000 });
  for (const line of log.split(/\r?\n/)) if (line.startsWith("LIVE ")) console.log(line);
  console.log(`${name}: OK (${Math.round((Date.now() - started) / 1000)} s)`);
}

const selected = only.length ? only : Object.keys(cases);
for (const name of selected) if (!cases[name] && !live[name]) throw new Error(`Unknown case ${name}. Cases: ${Object.keys({ ...cases, ...live }).join(", ")}`);
/** Every VS Code needs about two processors while it starts. */
async function runAll() {
  const results = [];
  const waiting = [...selected];
  const worker = async () => {
    for (let name = waiting.shift(); name; name = waiting.shift()) {
      results.push(await runCase(name).then(() => ({ status: "fulfilled" }), reason => ({ status: "rejected", reason })));
    }
  };
  await Promise.all(Array.from({ length: selected.some(name => live[name]) ? 1 : Math.max(1, Math.floor(cpus().length / 2)) }, worker));
  return results;
}
runAll().then(results => {
  const failures = results.filter(result => result.status === "rejected");
  for (const { reason } of failures) console.error(reason.message);
  console.log(`${install ? "Package" : "Sources"}: ${results.length - failures.length} of ${results.length} cases passed. Profiles and logs: ${profiles}`);
  process.exitCode = failures.length ? 1 : 0;
});
