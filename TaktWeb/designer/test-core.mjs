// Core tests without a browser: the Takt project host, document operations
// and history, merge with external edits, contracts, validation, commands
// and the binding shorthand. Works on a temporary copy of fixtures/.
//
//   node TaktWeb/designer/test-core.mjs

import assert from "node:assert/strict";
import { cp, mkdir, mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { spawnSync } from "node:child_process";
import { createSocket } from "node:dgram";
import { existsSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { packWeb } from "./host/pack-web.mjs";
import { frame, parseReplies } from "./host/plc-files.mjs";
import { ProjectHost, parseJsonc } from "./host/project-host.mjs";
import { planUpload, suggestedAddress, upload } from "./host/upload-web.mjs";
import { Workspace } from "./src/core/workspace.js";
import { Designer } from "./src/ui/app.js";
import { get, serialize } from "./src/core/json.js";
import { ProjectIndex, contentOf, walk } from "./src/core/project.js";
import { Contracts } from "./src/core/contracts.js";
import { Catalog } from "./src/core/catalog.js";
import { DEFAULT_DISPLAYS, displaySize, displaysOf, newDisplay, viewportOf } from "./src/core/displays.js";
import { validateProject, variantProfile } from "./src/core/validate.js";
import { Commands } from "./src/core/commands.js";
import { formatShorthand, parseShorthand, typeOf } from "./src/core/bindings.js";
import { assembleProject, bindWidget, detailVariant, evaluate, profileAccepts } from "../runtime/model.js";
import { CatalogProvider, readCatalog } from "../runtime/catalog-provider.js";
import { formatAs } from "../runtime/ui.js";
import { createRenderers, inkOn, readingFit } from "../runtime/renderers.js";
import { blindArrows, coverKinds, drawPlanSlats, drawSymbol, drawTank, symbolNames } from "../runtime/symbols.js";

const here = fileURLToPath(new URL(".", import.meta.url));
const schema = JSON.parse(await readFile(join(here, "../runtime/schema.json"), "utf8"));
const contracts = new Contracts(schema);
const temp = await mkdtemp(join(tmpdir(), "takt-designer-"));
await cp(join(here, "fixtures"), temp, { recursive: true });
const projectDir = join(temp, "DumDesigner");
if (!existsSync(join(projectDir, "out/DumDesigner.export.json"))) {
  // The export catalog is a build output: a fresh checkout makes it with the Takt CLI.
  const cli = process.env.TAKT_CLI || ["Debug", "Release"]
    .map(kind => join(here, "../../TaktCompiler/src/Takt.Cli/bin", kind, "net10.0", process.platform === "win32" ? "takt.exe" : "takt")).find(existsSync);
  assert(cli, "Sestavte Takt CLI (dotnet build TaktCompiler/Takt.slnx) nebo nastavte TAKT_CLI.");
  const built = spawnSync(cli, ["build", join(projectDir, "DumDesigner.taktproj")], { encoding: "utf8" });
  assert.equal(built.status, 0, built.stdout + built.stderr);
}
const host = new ProjectHost({ sharedLibrary: join(temp, "shared-widgets") });

async function open() {
  await host.open(projectDir);
  const { files } = await host.loadWeb();
  const workspace = new Workspace();
  workspace.load(files);
  const catalogJson = JSON.parse((await host.catalog()).text);
  const env = { workspace, contracts };
  const refresh = () => {
    env.index = new ProjectIndex(workspace);
    env.catalog = Catalog.fromExport(catalogJson, env.index.site?.components);
  };
  refresh();
  workspace.subscribe(refresh);
  const commands = new Commands(() => env);
  const run = command => workspace.transact(command.label, command.operations, { coalesce: command.coalesce });
  const errors = () => validateProject(env.index, contracts, env.catalog).filter(d => d.severity === "error");
  return { workspace, env, commands, run, errors };
}

const tests = [];
const test = (name, fn) => tests.push([name, fn]);

test("uložení potvrzuje jen odeslané změny a nedovolí zahodit novější úpravu", async () => {
  const workspace = new Workspace();
  const file = "site.json";
  workspace.load([{ path: file, text: '{"title":"A"}', revision: "a" }]);
  const edit = value => workspace.transact("Název", [{ file, op: "replace", path: "/title", value }]);
  let acknowledge;
  const app = Object.assign(Object.create(Designer.prototype), {
    workspace, diagnostics: [], setStatus() {}, render() {},
    host: { write: () => new Promise(resolve => { acknowledge = resolve; }) }
  });
  edit("B");
  const pending = app.save();
  edit("C");
  assert.equal(await app.save(), false);
  assert.equal(await app.confirmDiscard(), false);
  acknowledge({ revision: "b" });
  assert.equal(await pending, false);
  assert.deepEqual(workspace.pendingWrites(), [{ path: file, text: serialize({ title: "C" }), base: "b" }]);
  workspace.undo();
  assert.deepEqual(workspace.dirtyFiles(), []);
});

test("obnovení souboru při ukládání smazání zůstane neuložené a naopak", () => {
  const workspace = new Workspace();
  const file = "site.json";
  const text = serialize({ title: "A" });
  workspace.load([{ path: file, text, revision: "a" }]);
  workspace.transact("Odstranit", [{ file, op: "delete" }]);
  const [remove] = workspace.pendingWrites();
  workspace.undo();
  workspace.markSaved(remove, null);
  const [create] = workspace.pendingWrites();
  assert.deepEqual(create, { path: file, text, base: null });
  workspace.redo();
  workspace.markSaved(create, "b");
  assert.deepEqual(workspace.pendingWrites(), [{ path: file, delete: true, base: "b" }]);
});

test("souběžné vytvoření téhož souboru vyžaduje volbu celé verze", () => {
  for (const choice of ["mine", "theirs"]) {
    const workspace = new Workspace();
    const file = "pages/new.json";
    const mine = { title: "Místní" }, theirs = { title: "Externí" };
    workspace.transact("Vytvořit", [{ file, op: "create", value: mine }]);
    assert.deepEqual(workspace.external(file, serialize(theirs), "external"), { outcome: "conflict", pointers: [""] });
    assert.deepEqual(workspace.files.get(file), mine);
    assert.deepEqual(workspace.conflicts.get(file).theirs, theirs);
    workspace.resolveConflict(file, choice);
    assert.equal(workspace.conflicts.has(file), false);
    assert.deepEqual(workspace.files.get(file), choice === "mine" ? mine : theirs);
    assert.deepEqual(workspace.pendingWrites(), choice === "mine"
      ? [{ path: file, text: serialize(mine), base: "external" }] : []);
  }
});

test("externí kontrakty v katalogu zachovají vazby, volitelné členy a skupiny", async () => {
  const instance = (id, properties, commands) => ({
    id, path: "P." + id, area: "Zahrada",
    entities: [{ key: "main", name: id, contractId: "house.water_tank", properties, commands }]
  });
  const level = { access: "read", period: "fast", value: { type: "number", min: 0, max: 100, unit: "%" } };
  const fill = { binding: "field", parameters: [] };
  const input = {
    schema: "takt-export", schemaVersion: 1, devices: [],
    contractCatalog: {
      contracts: { "house.water_tank": { name: "Nádrž", attribute: "WaterTank", commands: { Fill: { write: { property: "Level", value: 100 } } } } },
      instances: [instance("rain", { Level: level }, { Fill: fill }), instance("other", {}, {})],
      groups: [{ id: "group", name: "Nádrže", members: ["rain", "rain"],
        commands: [{ contractId: "house.water_tank", entityKey: "main", name: "Fill", parameters: [] }] }]
    }
  };
  const catalog = Catalog.fromExport(input);
  const id = "contract:rain:main";
  assert.equal(catalog.device(id).properties.Level.period, "fast");
  assert.equal(catalog.device(id).group, "Zahrada");
  assert.equal(catalog.profile("house.water_tank").properties.Level, undefined);
  assert.equal(typeOf({ ref: "property", device: id, property: "Level" }, {}, catalog).type, "number");
  const preview = new CatalogProvider(readCatalog(input));
  assert.equal(preview.read(id, "Level"), 0);
  assert.equal((await preview.dispatch({ kind: "command", device: "group:group", command: "house.water_tank:main:Fill" })).outcome, "accepted");
  assert.equal(preview.read(id, "Level"), 100);
});

test("projekt Taktu: složka, .taktproj s komentáři a katalog překladače", async () => {
  const project = await host.open(projectDir);
  assert.equal(project.name, "DumDesigner");
  assert.equal(project.catalog, "out/DumDesigner.export.json");
  assert.equal(parseJsonc('{ // x\n "a": [1, 2,], /* y */ "b": "//" }').b, "//");
  const { env } = await open();
  assert.equal(env.catalog.query({ profile: "light" }).length, 62);
  assert.equal(env.catalog.query({ path: "Dum.svetla" }).length, 60);
  assert.equal(env.catalog.device("Dum.svetla[0]").name, "Obývací pokoj · Hlavní");
});

test("více projektů v jedné složce: výběr souboru a vlastní složka webu", async () => {
  const projectFile = join(projectDir, "DumDesigner.taktproj");
  const original = await readFile(projectFile, "utf8");
  const second = join(projectDir, "Garaz.taktproj");
  await writeFile(second, original.replace(/DumDesigner/g, "Garaz"));
  try {
    await assert.rejects(host.open(projectDir), /several Takt projects/);
    // The existing web/ may belong to either project: not opened silently.
    let project = await host.open(projectFile);
    assert.equal(project.hasWeb, false);
    assert.equal(project.foreignWeb, true);
    project = await host.setWebFolder("web");
    assert.equal(project.hasWeb, true);
    const text = await readFile(projectFile, "utf8");
    assert.match(text, /^\{\r?\n  "web": "web",/);
    assert.match(text, /\/\/ Testovací projekt/);
    assert.equal(parseJsonc(text).name, "DumDesigner");
    // The other project gets a web folder of its own.
    project = await host.open(second);
    assert.equal(project.hasWeb, false);
    project = await host.createWeb("Garáž");
    assert.equal(project.web, "web-Garaz");
    assert.equal(project.hasWeb, true);
    assert.equal(parseJsonc(await readFile(second, "utf8")).web, "web-Garaz");
  } finally {
    await writeFile(projectFile, original);
    await rm(second, { force: true });
    await rm(join(projectDir, "web-Garaz"), { recursive: true, force: true });
    await host.open(projectFile);
  }
});

test("chybějící katalog se hlásí, nic se nepodstrčí", async () => {
  await rm(join(projectDir, "out/DumDesigner.export.json.bak"), { force: true });
  const original = join(projectDir, "out/DumDesigner.export.json");
  const text = await readFile(original);
  await rm(original);
  await host.open(projectDir);
  const status = await host.catalog();
  await writeFile(original, text);
  assert.equal(status.status, "missing");
  assert.equal(status.path, "out/DumDesigner.export.json");
});

test("ukázkový web je platný a serializace je beze změny", async () => {
  const { workspace, errors } = await open();
  assert.deepEqual(errors(), []);
  for (const [path] of workspace.files) assert.equal(workspace.text(path), (await host.read(path)).text, path);
});

test("vložení 12 světel na půdorys, rozmístění a undo", async () => {
  const { workspace, env, commands, run, errors } = await open();
  const canvas = "/body/children/0/children/0";
  const before = get(workspace.files.get("pages/pudorys.json"), canvas).children.length;
  const ids = Array.from({ length: 12 }, (_, i) => "Dum.svetla[" + (20 + i) + "]");
  const command = commands.insertDevices(ids, { file: "pages/pudorys.json", parentPointer: canvas, x: 400, y: 270 });
  run(command);
  const children = get(workspace.files.get("pages/pudorys.json"), canvas).children;
  assert.equal(children.length, before + 12);
  const added = children.slice(before);
  assert(added.every(node => node.type === "marker" && node.kind === "light" && node.action.key === "selected"));
  assert.equal(new Set(added.map(node => node.x + ":" + node.y)).size, 12, "značky se nepřekrývají");
  assert.equal(command.select.length, 12);
  assert.deepEqual(errors(), []);
  const column = [0, 4, 8].map(i => command.select[i]);
  assert.equal(new Set(column.map(t => get(workspace.files.get(t.file), t.pointer).y)).size, 3);
  run(commands.align(column, "top"));
  assert.equal(new Set(column.map(t => get(workspace.files.get(t.file), t.pointer).y)).size, 1);
  assert.equal(workspace.undoStack.length, 2);
  workspace.undo();
  workspace.undo();
  assert.equal(get(workspace.files.get("pages/pudorys.json"), canvas).children.length, before);
  assert.equal(workspace.isDirty("pages/pudorys.json"), false);
  void env;
});

test("přesun mezi kontejnery a změna kontejneru", async () => {
  const { workspace, commands, run, errors } = await open();
  const file = "pages/prehled.json";
  const page = workspace.files.get(file);
  const stat = page.body.children[0].children[0];
  const command = commands.move([{ file, pointer: "/body/children/0/children/0" }], file, "/body/children/1/children/1", 0);
  run(command);
  assert.equal(get(page, command.select[0].pointer), stat, "přesun zachová identitu uzlu");
  assert.equal(command.select[0].pointer, "/body/children/1/children/1/children/0");
  assert.deepEqual(errors(), []);
  run(commands.setProperty([{ file, pointer: "/body/children/0" }], "layout", "split"));
  workspace.undo();
  workspace.undo();
  assert.equal(page.body.children[0].children[0], stat);
});

test("přesun v rámci jednoho pole dopředu i dozadu", async () => {
  const { workspace, commands, run } = await open();
  const file = "pages/prehled.json";
  const list = get(workspace.files.get(file), "/body/children/0/children");
  const [a, b] = list;
  run(commands.move([{ file, pointer: "/body/children/0/children/0" }], file, "/body/children/0", 2));
  assert.deepEqual(list, [b, a]);
  run(commands.move([{ file, pointer: "/body/children/0/children/1" }], file, "/body/children/0", 0));
  assert.deepEqual(list, [a, b]);
});

test("kolekce 60 světel z deklarace pole a změna šablony", async () => {
  const { workspace, env, commands, run, errors } = await open();
  const file = "pages/osvetleni.json";
  const command = commands.createCollection(file, "/body", 0, { path: "Dum.svetla" });
  run(command);
  const node = get(workspace.files.get(file), command.select[0].pointer);
  assert.equal(node.template.widget, "dum.lightRow");
  assert.equal(env.catalog.query(node.query).length, 60);
  assert.deepEqual(errors(), []);
  run(commands.setProperty([{ file, pointer: command.select[0].pointer + "/template" }], "widget", "dum.lightDetail"));
  assert.deepEqual(errors(), []);
});

test("nekompatibilní vazba se odmítne s vysvětlením", async () => {
  const { commands, run, errors } = await open();
  const file = "pages/prehled.json";
  run(commands.setProperty([{ file, pointer: "/body/children/0/children/0" }], "value", { ref: "property", device: "Dum.svetla[0]", property: "on" }));
  const [error] = errors();
  assert.match(error.message, /Type number expected/);
  assert.equal(error.pointer, "/body/children/0/children/0/value");
});

test("změna ID stránky aktualizuje navigaci, výchozí stránku a odkazy", async () => {
  const { workspace, commands, run, errors } = await open();
  const command = commands.renamePage("pudorys", "pudorys-1np");
  assert(command.references >= 2);
  run(command);
  assert.deepEqual(errors(), []);
  assert(workspace.files.get("site.json").navigation.some(item => item.page === "pudorys-1np"));
  run(commands.addPage({ id: "detail", title: "Detail", template: "zaluzie" }));
  assert.deepEqual(errors(), []);
  assert.equal(workspace.files.get("pages/detail.json").title, "Detail");
  assert.throws(() => commands.deletePage("pudorys-1np"), /place refers to the page/);
  workspace.undo();
  assert.equal(workspace.files.has("pages/detail.json"), false);
});

test("vlastní widget z výběru: vstupy a události, značka z půdorysu je platná", async () => {
  const { workspace, commands, run, errors } = await open();
  const file = "pages/pudorys.json";
  assert.throws(() => commands.extractWidget({ file, pointer: "/body/children/1" }, "shared:dum", "planDetail"), /page state/);
  // A marker becomes a widget: the device turns into an input, the select into an event.
  const marker = commands.extractWidget({ file, pointer: "/body/children/0/children/0/children/0" }, "shared:dum", "blindMarker");
  assert.equal(marker.operations[0].file, "shared:dum/blindMarker.json");
  assert.equal(marker.operations[0].value.inputs.device.profile, "cover");
  assert.deepEqual(marker.operations[0].value.body.action, { kind: "emit", event: "select", value: { ref: "input", key: "device" } });
  // On the canvas the instance is a placed element with the marker's position.
  const original = get(workspace.files.get(file), "/body/children/0/children/0/children/0");
  const placed = marker.operations[1].value;
  assert.equal(placed.type, "place");
  assert.deepEqual([placed.x, placed.y], [original.x, original.y]);
  assert.equal(placed.child.type, "widget");
  assert.deepEqual(placed.child.on.select, { kind: "select", key: "selected", value: { ref: "event" } });
  assert.equal(marker.operations[0].value.body.x, undefined);
  assert.equal(marker.operations[0].value.representation, "marker");
  run(marker);
  assert.deepEqual(errors(), []);
  // A marker on the canvas still needs its position.
  run(commands.setValue(file, "/body/children/0/children/0/children/1/x", undefined));
  assert.ok(errors().some(d => d.code === "position"));
});

test("knihovna widgetů: složka = jmenný prostor, jeden soubor na widget", async () => {
  const { workspace, env, commands, run, errors } = await open();
  const dum = env.index.libraries.find(library => library.path === "shared:dum");
  assert.equal(dum.present, true);
  assert.equal(dum.info.title, "Dům");
  assert.deepEqual(dum.widgets.map(widget => widget.path), ["shared:dum/blindDetail.json", "shared:dum/blindRow.json", "shared:dum/lightDetail.json", "shared:dum/lightRow.json"]);
  assert.equal(env.index.widgets.get("dum.lightRow").pointer, "");
  // A new widget is a new file; saving writes only that file.
  const marker = commands.extractWidget({ file: "pages/pudorys.json", pointer: "/body/children/0/children/0/children/0" }, "shared:dum", "blindMarker");
  assert.deepEqual(marker.operations[0], { file: "shared:dum/blindMarker.json", op: "create", value: marker.operations[0].value });
  run(marker);
  assert.throws(() => commands.createWidget("shared:dum", "blindMarker", {}), /already exists/);
  const writes = workspace.pendingWrites().map(write => write.path);
  assert.deepEqual(writes, ["pages/pudorys.json", "shared:dum/blindMarker.json"]);
  const created = workspace.pendingWrites().find(write => write.path === "shared:dum/blindMarker.json");
  await host.write(created.path, created.text, created.base);
  assert.ok((await host.listShared()).some(file => file.path === "shared:dum/blindMarker.json"));
  await rm(join(temp, "shared-widgets", "dum", "blindMarker.json"));
  workspace.undo();
  // A project library is a folder of the web; a missing one is reported.
  run({ label: "", operations: [{ file: "site.json", op: "add", path: "/libraries/-", value: "widgets/moje" }] });
  assert.ok(errors().some(d => d.code === "missing-library"));
  run(commands.createWidget("widgets/moje", "tlacitko", { inputs: {}, body: { type: "text", text: "Ahoj" } }));
  assert.equal(env.index.widgets.get("moje.tlacitko").path, "widgets/moje/tlacitko.json");
  assert.deepEqual(errors(), []);
  run({ label: "", operations: [{ file: "site.json", op: "add", path: "/libraries/-", value: "widgets/jine/moje" }] });
  assert.ok(errors().some(d => d.code === "namespace"));
});

test("přejmenování a odstranění widgetu: soubor, odkazy ve stránkách i widgetech, undo", async () => {
  const { workspace, env, commands, run, errors } = await open();
  const used = env.index.widgetReferences("dum.lightRow");
  assert.ok(used.length >= 1);
  // A nested reference: another widget uses lightRow in its body.
  run(commands.createWidget("shared:dum", "lightPair", { inputs: { device: { type: "component", profile: "light" } }, body: { type: "column", children: [{ type: "widget", widget: "dum.lightRow", inputs: { device: { ref: "input", key: "device" }, name: "A" } }] } }));
  const before = env.index.widgetReferences("dum.lightRow").length;
  assert.equal(before, used.length + 1);
  assert.throws(() => commands.renameWidget("dum.lightRow", "blindRow"), /already exists/);
  assert.throws(() => commands.renameWidget("dum.lightRow", "Spatne"), /lowercase letter/);
  assert.throws(() => commands.renameWidget("dum.lightRow", "blindrow"), /already exists/, "jen jiná velikost písmen");
  const rename = commands.renameWidget("dum.lightRow", "svetloRadek");
  assert.equal(rename.references, before);
  run(rename);
  assert.equal(env.index.widgets.has("dum.lightRow"), false);
  assert.equal(env.index.widgets.get("dum.svetloRadek").path, "shared:dum/svetloRadek.json");
  assert.equal(workspace.files.has("shared:dum/lightRow.json"), false);
  assert.equal(env.index.widgetReferences("dum.svetloRadek").length, before);
  assert.equal(env.index.widgets.get("dum.lightPair").definition.body.children[0].widget, "dum.svetloRadek");
  // The lightDetail variant of the shared detail on the floor plan is a reference too.
  run(commands.renameWidget("dum.lightDetail", "svetloDetail"));
  assert.ok(JSON.stringify(workspace.files.get("pages/pudorys.json")).includes('"light":"dum.svetloDetail"'));
  assert.deepEqual(errors(), []);
  // Saving deletes the old file and writes the new one.
  const writes = workspace.pendingWrites();
  assert.ok(writes.some(write => write.path === "shared:dum/lightRow.json" && write.delete));
  assert.ok(writes.some(write => write.path === "shared:dum/svetloRadek.json" && !write.delete));
  // One undo restores the file name and every reference.
  workspace.undo();
  workspace.undo();
  assert.equal(env.index.widgets.get("dum.lightRow").path, "shared:dum/lightRow.json");
  assert.equal(env.index.widgetReferences("dum.lightRow").length, before);
  assert.equal(env.index.widgets.get("dum.lightPair").definition.body.children[0].widget, "dum.lightRow");
  assert.deepEqual(errors(), []);
  workspace.redo();
  assert.ok(env.index.widgets.has("dum.svetloRadek"));
  workspace.undo();
  // Delete is refused while the widget is used, allowed when it is not.
  assert.throws(() => commands.deleteWidget("dum.lightRow"), /places use the widget .*widget dum\.lightPair/);
  run(commands.deleteWidget("dum.lightPair"));
  assert.equal(workspace.files.has("shared:dum/lightPair.json"), false);
  assert.equal(env.index.widgets.has("dum.lightPair"), false);
  workspace.undo();
  assert.ok(env.index.widgets.has("dum.lightPair"));
});

test("Runtime načte jen použité widgety, i vnořené, bez seznamu souborů", async () => {
  await host.open(projectDir);
  const read = async path => JSON.parse((await host.read(path)).text);
  const project = await assembleProject(read);
  assert.deepEqual([...project.widgets.keys()].sort(), ["dum.blindDetail", "dum.blindRow", "dum.lightDetail", "dum.lightRow"]);
  const demo = join(here, "../demo");
  const reference = await assembleProject(async path => JSON.parse(await readFile(join(demo, path), "utf8")));
  assert.ok(reference.widgets.has("dum.energy"));
  assert.ok(reference.widgets.has("dum.lightRow"), "widget použitý jen uvnitř jiného widgetu nebo detailu");
});

test("externí změna: sloučení bez konfliktu a konflikt téže vlastnosti", async () => {
  const { workspace, commands, run } = await open();
  const file = "pages/prehled.json";
  run(commands.setProperty([{ file, pointer: "" }], "title", "Můj přehled"));
  const theirs = JSON.parse(workspace.disk.get(file).text);
  theirs.description = "Upraveno ručně";
  assert.equal(workspace.external(file, serialize(theirs), "r2").outcome, "merged");
  assert.equal(workspace.files.get(file).title, "Můj přehled");
  assert.equal(workspace.files.get(file).description, "Upraveno ručně");
  theirs.title = "Jejich přehled";
  assert.equal(workspace.external(file, serialize(theirs), "r3").outcome, "conflict");
  assert.equal(workspace.files.get(file).title, "Můj přehled", "konflikt nic nepřepíše");
});

test("uložení s revizí odmítne novější soubor na disku", async () => {
  await host.open(projectDir);
  const page = await host.read("pages/zaluzie.json");
  await writeFile(join(projectDir, "web/pages/zaluzie.json"), page.text.replace("Žaluzie", "Žaluzie!"));
  const result = await host.write("pages/zaluzie.json", page.text, page.revision);
  assert.equal(result.conflict, true);
});

// A small contract catalog in the shape takt build writes: blinds with
// sibling entities, a garage door of another device class and an entity
// only for Home Assistant.
function houseExport() {
  const read = (type, extra = {}) => ({ access: "read", period: "fast", value: { type, ...extra } });
  const press = { Press: { binding: "method", parameters: [], commandId: 1 } };
  const regime = { Value: read("enum", { options: ["Auto", "Manual", "Night"].map((code, value) => ({ symbol: code, code, value })) }) };
  const blind = (id, index) => ({
    id, path: "Dum.blinds[" + index + "]", name: "Žaluzie " + id, area: "Pokoj", deviceId: id,
    entities: [
      { key: "main", name: "Žaluzie " + id, contractId: "takt.cover", deviceClass: "blind", clients: ["web", "ha"],
        properties: { Position: read("integer", { min: 0, max: 100 }), IsOpening: read("bool") }, commands: { Open: { binding: "method", parameters: [] } } },
      { key: "Regime", name: "Režim", contractId: "takt.sensor.enum", properties: regime, commands: {} },
      { key: "UpOrStop", name: "Nahoru", contractId: "takt.button", properties: {}, commands: press },
      { key: "Debug", name: "Ladění", contractId: "takt.button", clients: ["ha"], properties: {}, commands: press }
    ]
  });
  return {
    schema: "takt-export", schemaVersion: 1, devices: [],
    contractCatalog: {
      contracts: { "takt.cover": { name: "Žaluzie" }, "takt.sensor.enum": { name: "Výčet" }, "takt.button": { name: "Tlačítko" } },
      instances: [blind("zal_1", 0), blind("zal_2", 1), {
        id: "vrata", path: "Dum.garage", name: "Vrata", area: "Garáž", deviceId: "vrata",
        entities: [{ key: "main", name: "Vrata", contractId: "takt.cover", deviceClass: "garage", clients: ["web"],
          properties: { IsClosed: read("bool") }, commands: { Open: { binding: "method", parameters: [] } } }]
      }],
      groups: []
    }
  };
}

test("entity jen pro jiné klienty (Clients) web neukáže ani nenabídne", () => {
  const catalog = Catalog.fromExport(houseExport());
  assert.ok(catalog.device("contract:zal_1:UpOrStop"));
  assert.equal(catalog.device("contract:zal_1:Debug"), undefined);
  const preview = new CatalogProvider(readCatalog(houseExport()));
  assert.equal(preview.component("contract:zal_1:Debug"), undefined);
  assert.deepEqual(catalog.siblingKeys("takt.cover").map(([key]) => key), ["Regime", "UpOrStop"]);
});

test("výrazy entity, map a all a jejich typy v Designeru", () => {
  const provider = new CatalogProvider(readCatalog(houseExport()));
  const ctx = { inputs: { device: "contract:zal_1:main" }, local: {}, global: {} };
  const device = { ref: "input", key: "device" };
  const regime = { ref: "property", device: { ref: "entity", device, key: "Regime" }, property: "Value" };
  assert.equal(evaluate({ ref: "entity", device, key: "Regime" }, ctx, provider), "contract:zal_1:Regime");
  assert.equal(evaluate({ ref: "entity", device, key: "Chybí" }, ctx, provider), null);
  const mode = { ref: "map", value: regime, cases: { Auto: "Automatika", Manual: "Ručně" }, default: "jiný", missing: "bez dat" };
  assert.equal(evaluate(mode, ctx, provider), "Automatika");
  assert.equal(evaluate({ ...mode, value: { ref: "property", device: null, property: "Value" } }, ctx, provider), "bez dat");
  assert.equal(evaluate({ ...mode, value: "Night" }, ctx, provider), "jiný");
  assert.equal(evaluate({ ref: "map", value: true, cases: { true: 1 } }, ctx, provider), 1);
  assert.equal(evaluate({ ref: "all", of: [true, true] }, ctx, provider), true);
  assert.equal(evaluate({ ref: "all", of: [true, null] }, ctx, provider), undefined);
  assert.equal(evaluate({ ref: "all", of: [false, null] }, ctx, provider), false);

  const catalog = Catalog.fromExport(houseExport());
  const scope = { inputs: { device: { type: "component", profile: "takt.cover#blind" } } };
  assert.deepEqual(typeOf({ ref: "entity", device, key: "Regime" }, scope, catalog).profile, "takt.sensor.enum");
  assert.match(typeOf({ ref: "entity", device, key: "Chybí" }, scope, catalog).error, /has no entity/);
  assert.equal(typeOf(regime, scope, catalog).type, "string");
  assert.equal(typeOf({ ref: "property", device, property: "Position" }, scope, catalog).type, "number");
  assert.equal(typeOf({ ref: "all", of: [true] }, scope, catalog).type, "boolean");
});

test("třída zařízení zužuje profil vstupu widgetu i variantu detailu", () => {
  const catalog = Catalog.fromExport(houseExport());
  assert.equal(catalog.profile("takt.cover").properties.Position, undefined);
  assert.ok(catalog.profile("takt.cover#blind").properties.Position);
  assert.deepEqual(catalog.query({ profile: "takt.cover#garage" }).map(device => device.id), ["contract:vrata:main"]);
  assert.equal(profileAccepts("takt.cover", "takt.cover", "garage"), true);
  assert.equal(profileAccepts("takt.cover#blind", "takt.cover", "garage"), false);
  assert.equal(profileAccepts("takt.cover", "takt.cover#garage"), true);
  assert.equal(profileAccepts("takt.cover#blind", "takt.cover"), false);
  assert.equal(variantProfile("takt.cover#garage", catalog).profile, "takt.cover#garage");
  assert.match(variantProfile("takt.cover#awning", catalog).problem, /class awning/);
  assert.equal(variantProfile("@Dum.garage", catalog).profile, "takt.cover");
  assert.match(variantProfile("@Dum.blinds", catalog).problem, /different profiles/);

  const provider = new CatalogProvider(readCatalog(houseExport()));
  const variants = { "takt.cover#blind": "a.blind", "takt.cover#garage": "a.garage", "@Dum.garage": "a.path", "takt.cover": "a.any" };
  assert.equal(detailVariant(variants, provider.component("contract:zal_1:main")), "a.blind");
  assert.equal(detailVariant(variants, provider.component("contract:vrata:main")), "a.path");
  assert.equal(detailVariant({ "takt.cover": "a.any" }, provider.component("contract:vrata:main")), "a.any");
  const widget = { inputs: { device: { type: "component", profile: "takt.cover#blind" } }, body: { type: "text", text: "x" } };
  assert.ok(bindWidget("a.blind", widget, { device: "contract:zal_1:main" }, provider));
  assert.throws(() => bindWidget("a.blind", widget, { device: "contract:vrata:main" }, provider), /Incompatible input/);
});

test("plocha s okrajem: prvek mimo obrázek je platný, mimo plochu se hlásí", async () => {
  const { workspace, env } = await open();
  const file = "pages/pudorys.json";
  const canvas = workspace.files.get(file).body.children[0].children[0];
  const pointer = "/body/children/0/children/0";
  const diagnostics = () => validateProject(env.index, contracts, env.catalog).filter(d => d.file === file && d.code === "outside");
  const place = x => ({ type: "place", x, y: 10, child: { type: "text", text: "T" } });
  workspace.transact("Okraj", [
    { file, op: "add", path: pointer + "/originX", value: -40 },
    { file, op: "add", path: pointer + "/children/-", value: place(-20) },
    { file, op: "add", path: pointer + "/children/-", value: place(-60) }]);
  assert.equal(canvas.width > 0, true);
  const found = diagnostics();
  assert.equal(found.length, 1, JSON.stringify(found));
  assert.match(found[0].message, /outside the free canvas/);
});

test("umístěný prvek a jeho obsah jsou v Designeru jeden prvek", async () => {
  const { workspace, env, commands, run, errors } = await open();
  const file = "pages/pudorys.json";
  const canvas = "/body/children/0/children/0";
  const count = get(workspace.files.get(file), canvas).children.length;
  const pointer = canvas + "/children/" + count;
  run({ label: "x", operations: [{ file, op: "add", path: pointer, value: { type: "place", x: 100, y: 100, w: 60, h: 40, child: { type: "text", text: "T" } } }] });
  const place = get(workspace.files.get(file), pointer);
  // Choosing the content gives the placed element; the content is still reachable.
  const item = env.index.element({ file, pointer: pointer + "/child" });
  assert.deepEqual([item.pointer, item.node], [pointer, place]);
  assert.deepEqual(contentOf(item), { file, pointer: pointer + "/child", node: place.child });
  const marker = env.index.element({ file, pointer: canvas + "/children/0" });
  assert.equal(marker.pointer, canvas + "/children/0");
  assert.equal(contentOf(marker).node, marker.node);
  assert.throws(() => commands.group([item]), /free canvas/);
  run(commands.geometry([item], [{ x: 101, y: 100 }]));
  assert.equal(get(workspace.files.get(file), pointer).x, 101);
  run(commands.remove([item]));
  assert.equal(get(workspace.files.get(file), canvas).children.length, count);
  assert.deepEqual(errors(), []);
});

test("předci uzlu odpovídají průchodu stromem", async () => {
  const { env } = await open();
  for (const root of env.index.roots()) {
    const entries = [...walk(root.value, root.pointer)];
    for (const { pointer } of entries) {
      const expected = entries.filter(entry => pointer === entry.pointer || pointer.startsWith(entry.pointer + "/"));
      assert.deepEqual(env.index.ancestry(root.file, pointer + "/x").chain, expected, pointer);
      assert.deepEqual(env.index.ancestry(root.file, pointer).chain, expected, pointer);
    }
  }
});

test("kontrola hluboko zanořené stránky neroste exponenciálně a chyby zůstávají", async () => {
  const { env, run, workspace } = await open();
  const file = "pages/prehled.json";
  // Trying every container type at each level would take 5^12 steps here.
  let node = { type: "text", bogus: 1 };
  for (let i = 0; i < 12; i++) node = { type: "column", children: [node] };
  const at = get(workspace.files.get(file), "/body/children").length;
  let steps = 0;
  const counted = Object.assign(Object.create(contracts), { resolve: part => { steps++; return contracts.resolve(part); } });
  validateProject(env.index, counted, env.catalog);
  const before = steps;
  run({ label: "x", operations: [{ file, op: "add", path: "/body/children/" + at, value: node }] });
  steps = 0;
  const messages = validateProject(env.index, counted, env.catalog).filter(d => d.code === "schema").map(d => d.message);
  assert.deepEqual(messages.sort(), ["The property “bogus” is not allowed.", "The required property “text” is missing."]);
  assert(steps - before < 5000, "kroků navíc: " + (steps - before));
});

test("dvojice hodnot v půdorysu: schéma, vazby a písmo podle velikosti prvku", async () => {
  const { workspace, env, run } = await open();
  const file = "pages/pudorys.json";
  const canvas = "/body/children/0/children/0";
  const pointer = canvas + "/children/" + get(workspace.files.get(file), canvas).children.length;
  const position = { ref: "property", device: "Dum.zaluzie[0]", property: "position" };
  const add = child => run({ label: "x", operations: [{ file, op: "add", path: pointer, value: { type: "place", x: 100, y: 100, w: 38, h: 26, child: { type: "value", value: position, unit: "%", ...child } } }] });
  const problems = () => validateProject(env.index, contracts, env.catalog).filter(d => d.severity === "error").map(d => d.message);
  add({ second: position, background: "#ffffff", transparency: 50 });
  assert.deepEqual(problems(), []);
  workspace.undo();
  add({ second: { ...position, property: "chybi" } });
  assert.match(problems().join(), /Second value: .*chybi/);
  workspace.undo();
  add({ background: "red", transparency: 101 });
  assert.equal(problems().length, 2);
  assert.equal(contracts.get("value").property("background").editor, "color");
  // Two lines fit the height; a wide box puts them side by side.
  const pair = readingFit({ w: 38, h: 26 }, 2);
  assert(!pair.wide && pair.size * 1.2 * 2 <= 26 && pair.size > 9);
  const wide = readingFit({ w: 80, h: 13 }, 2);
  assert(wide.wide && wide.size * 1.2 <= 13);
  assert.deepEqual([inkOn("#ffffff"), inkOn("#1e3a8a")], ["#1f2937", "#ffffff"]);
});

test("šipky pohybu žaluzie jsou vedle okna, ne na jeho konci", () => {
  const wide = { w: 54, h: 14 }, tall = { w: 14, h: 60 };
  // An arrow is 10 wide and 8 high; `up` is its bottom line, `down` its top line.
  for (const [side, above] of [["top", true], ["left", true], ["bottom", false], ["right", false], [undefined, false]]) {
    const { x, up, down } = blindArrows(wide, side);
    assert.equal(x + 5, wide.w / 2);
    assert(above ? up < 0 && down + 8 < 0 : up - 8 > wide.h && down > wide.h, String(side));
  }
  assert(blindArrows(tall, "left").x + 10 < 0);
  assert(blindArrows(tall, "right").x > tall.w);
});

test("symboly: schéma nabízí všechny kresby, lavice vyplní prvek prkny", () => {
  const symbols = contracts.get("symbol").property("symbol");
  assert.deepEqual([...symbols.options].sort(), [...symbolNames].sort());
  const previous = globalThis.document;
  const element = tag => ({ tag, children: [], attributes: {}, setAttribute(key, value) { this.attributes[key] = value; }, append(item) { this.children.push(item); }, replaceChildren() { this.children = []; } });
  globalThis.document = { createElementNS: (ns, tag) => element(tag) };
  try {
    for (const [w, h] of [[105, 29], [28, 64]]) {
      const root = element("svg");
      drawSymbol(root, "bench", { w, h });
      const boards = root.children.find(item => item.tag === "g").children.map(item => item.attributes);
      const [at, size, along] = w >= h ? ["y", "height", "width"] : ["x", "width", "height"];
      assert(boards.length > 2 && boards.every(board => Number(board[along]) === Math.max(w, h)));
      assert(Math.abs(Number(boards.at(-1)[at]) + Number(boards.at(-1)[size]) - Math.min(w, h)) < 1e-6);
    }
  } finally {
    globalThis.document = previous;
  }
});

test("symbol: první klepnutí vybírá, další na vybraném přepíná podle stavu", () => {
  for (const name of ["turnOn", "turnOff"]) assert(contracts.get("symbol").property(name).actions.includes("command"));
  const previous = globalThis.document;
  const element = () => {
    const item = { style: {}, listeners: {}, classList: { add() {}, remove() {}, toggle() {} } };
    for (const name of ["append", "replaceChildren", "setAttribute"]) item[name] = () => {};
    item.addEventListener = (name, listener) => { item.listeners[name] = listener; };
    return item;
  };
  globalThis.document = { createElement: element, createElementNS: element };
  try {
    const values = { selected: null, active: false }, watchers = [], executed = [];
    const runtime = {
      evaluate: expr => expr && typeof expr === "object" ? values[expr.key] : expr,
      watch(expr, ctx, scope, apply) { const run = () => apply(this.evaluate(expr)); watchers.push(run); run(); },
      execute(action, ctx) {
        if (action.kind === "emit") return this.execute(ctx.events.actions[action.event], ctx.events.context);
        executed.push(action.command ?? "select");
        if (action.kind === "select") values[action.key] = "lamp";
        watchers.forEach(run => run());
      }
    };
    const command = name => ({ kind: "command", device: "lamp", command: name, args: {} });
    const node = { type: "symbol", symbol: "bulb", active: { ref: "state", key: "active" },
      action: { kind: "emit", event: "select", value: "lamp" }, turnOn: command("TurnOn"), turnOff: command("TurnOff") };
    const ctx = { events: { actions: { select: { kind: "select", key: "selected", value: "lamp" } }, context: {} } };
    const control = createRenderers(runtime).symbol(node, ctx, []);
    const click = (active, selected) => {
      Object.assign(values, { active, selected });
      watchers.forEach(run => run());
      executed.length = 0;
      control.listeners.click();
      return executed.join();
    };
    assert.equal(click(false, null), "select");
    assert.equal(click(true, "other"), "select");
    assert.equal(click(false, "lamp"), "TurnOn");
    assert.equal(click(true, "lamp"), "TurnOff");
    assert.equal(click(undefined, "lamp"), "select");
  } finally {
    globalThis.document = previous;
  }
});

test("vrata, brána a nádrž: kresba se posune podle polohy", () => {
  const previous = globalThis.document;
  const element = () => ({ attributes: {}, children: [], setAttribute(key, value) { this.attributes[key] = String(value); }, append(...items) { this.children.push(...items); } });
  globalThis.document = { createElementNS: element };
  const all = root => [root, ...root.children.flatMap(all)];
  const moved = root => all(root).map(item => item.attributes.transform).filter(Boolean);
  try {
    for (const [draw, closed, open] of [
      [coverKinds.garage, "translate(0 0)", "translate(0 -50)"],
      [coverKinds.gate, "translate(0 0)", "translate(102 0)"],
      [drawTank, "translate(0 56)", "translate(0 0)"]
    ]) {
      const graphic = element(), set = draw(graphic);
      set(0);
      assert.deepEqual(moved(graphic).map(value => value.replace("-0", "0")), [closed]);
      set(100);
      assert.deepEqual(moved(graphic), [open]);
    }
  } finally {
    globalThis.document = previous;
  }
});

test("žaluzie v půdorysu: proužky přes celé okno, zavřená je souměrná", () => {
  const previous = globalThis.document;
  globalThis.document = { createElementNS: () => ({ attributes: {}, setAttribute(key, value) { this.attributes[key] = Number(value); } }) };
  try {
    for (const [w, h] of [[14, 60], [13, 29], [54, 14], [69, 14]]) for (const tilt of [0, 50, 100]) {
      const slats = [];
      const target = { replaceChildren() { slats.length = 0; }, append: item => slats.push(item.attributes) };
      const vertical = h >= w, total = vertical ? h : w;
      const [at, size, across, full] = vertical ? ["y", "height", "width", w] : ["x", "width", "height", h];
      assert.equal(drawPlanSlats(target, { w, h }, 0, tilt), null);
      assert(slats.length > 3 && slats.every(slat => slat[across] === full));
      assert.equal(slats[0][at], 0);
      assert(Math.abs(slats.at(-1)[at] + slats.at(-1)[size] - total) < 1e-6, w + "x" + h + " " + tilt);
      assert(slats.every(slat => Math.abs(slat[size] - slats[0][size]) < 1e-6));
      assert.deepEqual(drawPlanSlats(target, { w, h }, 100, tilt), { x: 0, y: 0, w, h });
      assert.equal(slats.length, 0);
      const open = drawPlanSlats(target, { w, h }, 50, tilt);
      assert.equal(open[vertical ? "h" : "w"], total / 2);
    }
  } finally {
    globalThis.document = previous;
  }
});

test("datum, čas a doba jako na stránkách PLC; doba se edituje v minutách", async () => {
  assert.equal(formatAs("2026-12-21", "date"), "21 Dec 2026");
  assert.equal(formatAs("2026-12-21T06:05:59", "datetime"), "21 Dec 2026 06:05");
  assert.equal(formatAs("1970-01-01T00:00:00", "datetime"), "—");
  assert.equal(formatAs("06:30:00.000", "time"), "06:30");
  assert.equal(formatAs(725000, "duration"), "12:05");
  assert.equal(formatAs(3725000, "duration"), "1:02:05");
  assert.equal(formatAs(undefined, "duration"), "—");

  const { workspace, commands, errors } = await open();
  const device = { id: "contract:zavl1:Length", contractId: "takt.duration", name: "Délka", properties: {
    Value: { type: "number", logicalType: "duration", writable: true, min: 0, max: 86400000, step: 1 } } };
  const scope = { selectionKey: "selected" };
  const field = commands.makeNode(device, { id: "field:Value", representation: "control" }, "pages/prehled.json", new Set(), scope);
  assert.deepEqual([field.kind, field.scale, field.unit, field.min, field.max, field.step], ["number", 60000, "min", 0, 1440, 1]);
  const reading = commands.makeNode(device, { id: "value:Value", representation: "value" }, "pages/prehled.json", new Set(), scope);
  assert.deepEqual([reading.type, reading.format], ["text", "duration"]);
  const file = "pages/prehled.json";
  const before = errors().length;
  workspace.transact("Formáty", [
    { file, op: "add", path: "/body/children/-", value: { type: "text", text: "2026-12-21", format: "date" } },
    { file, op: "add", path: "/body/children/-", value: { type: "field", label: "Délka", kind: "number", value: 5, scale: 60000, unit: "min",
      action: { kind: "navigate", page: "prehled" } } },
    { file, op: "add", path: "/body/children/-", value: { type: "grid", layout: "cards", children: [{ type: "stat", label: "Vítr", value: 1, icon: "wind" }] } }]);
  assert.equal(errors().length, before, JSON.stringify(errors()));
});

test("zkrácený zápis vazeb je převoditelný oběma směry", () => {
  const cases = [
    ["=@Dum.svetla[0].on", { ref: "property", device: "Dum.svetla[0]", property: "on" }],
    ["=input.device.position", { ref: "property", device: { ref: "input", key: "device" }, property: "position" }],
    ["=item.name", { ref: "item", key: "name" }],
    ["=state.selected", { ref: "state", key: "selected" }],
    ["=event", { ref: "event" }],
    ["=count(light).on==true", { ref: "count", query: { profile: "light" }, property: "on", equals: true }],
    ["==1", "=1"]
  ];
  for (const [text, expr] of cases) {
    assert.deepEqual(parseShorthand(text), expr, text);
    assert.equal(formatShorthand(expr), text, text);
  }
  assert.throws(() => parseShorthand("=foo"));
});

test("balení webu pro PLC: složka z .taktproj, vlastní a cizí INDEX.HTM", async () => {
  const folder = join(temp, "Baleni");
  await cp(join(here, "fixtures", "DumDesigner"), folder, { recursive: true });
  const other = new ProjectHost({ sharedLibrary: join(temp, "shared-widgets") });
  try {
    await other.open(folder);
    const file = other.project.file;
    const settings = parseJsonc(await readFile(file, "utf8"));
    delete settings.export;
    await writeFile(file, JSON.stringify(settings));
    assert.equal((await other.open(file)).pack, null);
    assert.equal((await packWeb(other)).ok, false);
    await writeFile(file, JSON.stringify({ ...settings, export: { webDirectory: "SendRoot/WWW" } }));
    assert.equal((await other.open(file)).pack, "SendRoot/WWW");
    const first = await packWeb(other);
    assert.equal(first.ok, true, first.output);
    assert.equal(first.missingBindings, true);
    assert.equal(first.foreignIndex, false);
    const output = join(folder, "SendRoot", "WWW");
    assert.match(await readFile(join(output, "TKLIVE.HTM"), "utf8"), /TKLIVE\.GZ/);
    assert.match(await readFile(join(output, "INDEX.HTM"), "utf8"), /url=TKLIVE\.HTM/);
    // The same web packs to the same bytes, so an upload can skip it.
    const packed = JSON.parse(/globalThis\.TaktWebProject = (.*);\n/.exec(await readFile(join(output, "TKLIVE.JS"), "utf8"))[1]);
    for (const list of [packed.pages, packed.widgets]) assert.deepEqual(list.map(([key]) => key), list.map(([key]) => key).sort());
    await writeFile(join(output, "INDEX.HTM"), "WebMaker");
    await writeFile(join(output, "TKBIND.JS"), "");
    const second = await packWeb(other);
    assert.deepEqual([second.ok, second.foreignIndex, second.missingBindings], [true, true, false]);
    assert.equal(await readFile(join(output, "INDEX.HTM"), "utf8"), "WebMaker");
  } finally {
    other.close();
  }
});

// A PLC with the file service 6c 28; every third datagram gets no reply.
async function filePlc(files) {
  const socket = createSocket("udp4");
  const handles = new Map();
  let received = 0;
  const reply = (status, ...rest) => {
    const head = Buffer.alloc(28);
    [status, ...rest].forEach((value, i) => head.writeUInt32LE(value, i * 4));
    return head;
  };
  const serve = data => {
    const at = i => data.readUInt32LE(i);
    if (data[0] === 2) {
      const name = data.subarray(6, -1).toString();
      if (data[1] === 1 && !files.has(name)) return reply(5);
      if (data[1] === 6) files.set(name, Buffer.alloc(at(2)));
      handles.set(6, name);
      return reply(0, 6, files.get(name).length);
    }
    const name = handles.get(6);
    if (data[0] === 3) {
      if (data[6] && data.subarray(18).some(Boolean)) return reply(25);
      handles.delete(6);
      return reply(0);
    }
    const [, offset, count] = [at(1), at(5), at(9)];
    if (data[0] === 5) data.copy(files.get(name), offset, 13);
    const head = reply(0, 6, offset, count).subarray(0, 16);
    return data[0] === 5 ? head : Buffer.concat([head, files.get(name).subarray(offset, offset + count)]);
  };
  socket.on("message", (data, from) => {
    const frames = [];
    for (let i = 6; i < data.length; i += 6 + data[i + 1]) frames.push(data.subarray(i + 8, i + 4 + data[i + 1]));
    if (++received % 3 === 0 && [4, 5].includes(frames[0][0])) return;
    const inner = Buffer.concat(frames.map(item => {
      const payload = Buffer.concat([Buffer.from([0x7d, 0, 8]), serve(item)]);
      return Buffer.concat([Buffer.from([0x68, payload.length, payload.length, 0x68]), payload, Buffer.from([payload.reduce((a, b) => a + b, 0) & 255, 0x16])]);
    }));
    socket.send(Buffer.concat([data.subarray(0, 4), Buffer.from([inner.length >> 8, inner.length & 255]), inner]), from.port, from.address);
  });
  await new Promise(done => socket.bind(0, "127.0.0.1", done));
  return { address: "127.0.0.1:" + socket.address().port, handles, close: () => socket.close() };
}

test("nahrání webu do PLC: jen změněné soubory, stejný překlad, opakování ztracených paketů", async () => {
  assert.equal(frame(Buffer.from("0206060000002f2f5757572f544b544553542e54585400", "hex")).toString("hex"), "681b1b68007d6c280206060000002f2f5757572f544b544553542e54585400be16");
  assert.throws(() => parseReplies(Buffer.from("100000000016", "hex"), 1));
  const directory = join(temp, "Nahrani");
  const pack = join(directory, "SendRoot", "WWW");
  await mkdir(pack, { recursive: true });
  const project = { directory, name: "Dum", packDirectory: pack };
  const revision = value => 'window.TaktRevision = "' + value + '";';
  const local = { "TKREV.JS": revision("01234567"), "A0000001.PNG": "obrazek", "TKSTYLE.CSS": "a".repeat(221), "TKLIVE.GZ": "g", "TKLIVE.JS": "skript ".repeat(700), "TKLIVE.HTM": "nova", "INDEX.HTM": "WebMaker" };
  for (const [name, text] of Object.entries(local)) await writeFile(join(pack, name), text);
  await writeFile(join(directory, "DUM.PLC"), 'ipaddr="192.0.2.22"\r\nipaddr2="127.0.0.1"\r\n');
  assert.equal(await suggestedAddress(project), "192.0.2.22");
  const files = new Map([["//WWW/TKREV.JS", Buffer.from(revision("89abcdef"))], ["//WWW/A0000001.PNG", Buffer.from("obrazek")], ["//WWW/INDEX.HTM", Buffer.from("puvodni")]]);
  const plc = await filePlc(files);
  try {
    await assert.rejects(planUpload(project, "SendRoot/WWW", plc.address), /another build/);
    files.set("//WWW/TKREV.JS", Buffer.from(revision("01234567")));
    const plan = await planUpload(project, "SendRoot/WWW", plc.address);
    assert.deepEqual(plan.files.map(file => file.name), ["TKSTYLE.CSS", "TKLIVE.GZ", "TKLIVE.JS", "TKLIVE.HTM"]);
    assert.equal(files.has("//WWW/TKLIVE.HTM"), false);
    await upload(plan);
    assert.equal(files.get("//WWW/TKLIVE.JS").toString(), local["TKLIVE.JS"]);
    assert.equal(files.get("//WWW/INDEX.HTM").toString(), "puvodni");
    assert.equal((await planUpload(project, "SendRoot/WWW", plc.address)).files.length, 0);
    assert.equal(plc.handles.size, 0);
    await assert.rejects(planUpload(project, "SendRoot/WWW", "10.0.0"), /address of the PLC/);
    await assert.rejects(planUpload(project, "www", plc.address), /SendRoot/);
  } finally {
    plc.close();
  }
});

test("displeje: výchozí seznam, vlastní velikosti webu, otočení a kontrola podle schématu", async () => {
  assert.equal(viewportOf(undefined, {}).id, DEFAULT_DISPLAYS[0].id);
  const { env, workspace, commands } = await open();
  const errors = () => validateProject(env.index, contracts, env.catalog).filter(d => d.pointer.startsWith("/displays"));
  const list = [...displaysOf(env.index.site), newDisplay(DEFAULT_DISPLAYS)];
  const edit = value => {
    const command = commands.setValue("site.json", "/displays", value);
    workspace.transact(command.label, command.operations);
    env.index = new ProjectIndex(workspace);
  };
  edit(list);
  assert.deepEqual(errors(), []);
  assert.deepEqual(displaysOf(env.index.site), list);
  assert.equal(new Set(list.map(display => display.id)).size, list.length);
  const view = viewportOf(env.index.site, { id: "tablet-small", rotated: true });
  assert.deepEqual([view.width, view.height, view.label], [600, 1024, "Smaller tablet"]);
  assert.deepEqual(viewportOf(env.index.site, { id: "phone", width: 500, height: 700 }), { id: "custom", label: "Custom", kind: "phone", width: 500, height: 700, rotated: false });
  assert.deepEqual([displaySize("", 800), displaySize("abc", 800), displaySize(10, 800), displaySize(1024.4, 800)], [800, 800, 240, 1024]);
  edit([{ ...list[0], width: 10 }]);
  assert.equal(errors().length, 1);
});

test("tabulka: název a poměrná šířka sloupce podle schématu", async () => {
  const { env, workspace, commands } = await open();
  const file = "pages/pudorys.json";
  const cell = { type: "text", text: { ref: "item", key: "name" } };
  const errors = columns => {
    const command = commands.setValue(file, "/body", { type: "table", query: {}, columns });
    workspace.transact(command.label, command.operations);
    env.index = new ProjectIndex(workspace);
    return validateProject(env.index, contracts, env.catalog).filter(d => d.pointer.startsWith("/body/columns"));
  };
  assert.deepEqual(errors([{ label: "Okruh", width: 1.35, cell }, { label: "Stav", cell }]), []);
  assert.notEqual(errors([{ label: "Okruh", width: 0, cell }]).length, 0);
  assert.notEqual(errors([{ title: "Okruh", cell }]).length, 0);
});

try {
  for (const [name, fn] of tests) {
    try {
      await fn();
      console.log("ok   " + name);
    } catch (error) {
      process.exitCode = 1;
      console.log("FAIL " + name + "\n" + (error.stack ?? error));
    }
  }
} finally {
  host.close();
  await rm(temp, { recursive: true, force: true });
}
