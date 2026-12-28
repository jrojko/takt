// The sources of the Designer and the runtime are English and every text has a
// Czech version with the same values. Reads the sources as text.
//
//   node TaktWeb/designer/test-i18n.mjs

import assert from "node:assert/strict";
import { readdir, readFile } from "node:fs/promises";
import { setLanguage, tr, translate, webContent, webText } from "./src/i18n.js";
import designerTexts from "./src/texts-cs.js";
import runtimeTexts from "../runtime/texts-cs.js";

const root = new URL("../", import.meta.url);
const czech = /[ěščřžýáíéúůťďňóĚŠČŘŽÝÁÍÉÚŮŤĎŇÓ]/;
const read = path => readFile(new URL(path, root), "utf8");
const list = async (folder, extension) => (await readdir(new URL(folder, root))).filter(name => name.endsWith(extension)).map(name => folder + name);

// Constants translated where they are shown, not where they are written.
const lookedUp = { "runtime/theme.js": /SCHEME_LABELS = \{(.*)\}/, "runtime/forecast.js": /const (?:KINDS|DAYS) = \[([\s\S]*?)\];/g, "runtime/runtime-package.mjs": /translate\("cs", (".*?")\)/ };
const ownNames = ["Čeština", "Knihovna widgetů"];   // the language itself and the Czech folder name

const unquote = text => { try { return JSON.parse(text); } catch { return text.slice(1, -1); } };   // "\0" is not JSON
const token = /\/\/[^\n]*|\/\*[\s\S]*?\*\/|"(?:[^"\\\n]|\\.)*"|'(?:[^'\\\n]|\\.)*'|`(?:[^`\\]|\\.)*`|(?<=[(,=:[!&|?{};]\s*)\/(?![*/])(?:[^/\\\n[]|\\.|\[(?:[^\]\\\n]|\\.)*\])+\/[a-z]*/g;

function literals(source) {
  const found = [];
  for (const { 0: text, index } of source.matchAll(token)) {
    if (text.startsWith("\"")) found.push({ text: unquote(text), translated: /\b(?:tr\(|webText\([^()"]*, )$/.test(source.slice(0, index)) });
    else if (text.startsWith("`")) {
      const inner = text.slice(1, -1).replace(/\btr\(("(?:[^"\\]|\\.)*")/g, (_, key) => { found.push({ text: unquote(key), translated: true }); return ""; });
      if (czech.test(inner)) found.push({ text: inner, translated: false });
    } else if (text.startsWith("'") && czech.test(text)) found.push({ text: text.slice(1, -1), translated: false });
  }
  return found;
}

const files = [
  ...(await list("runtime/", ".js")).filter(name => !/(\.test|i18n|texts-cs)\.js$/.test(name)), "runtime/pack-foxtrot-l.mjs", "runtime/runtime-package.mjs",
  ...await list("designer/src/core/", ".js"), ...await list("designer/src/ui/", ".js"), ...await list("designer/host/", ".mjs"),
  "designer/server.mjs", "designer/launch-port.mjs", "designer/surface.js"
];
const all = { ...runtimeTexts, ...designerTexts };
const problems = [];
const used = new Set();
for (const file of files) {
  const source = await read(file);
  const known = file.startsWith("runtime/") ? runtimeTexts : all;
  const required = literals(source).filter(({ text, translated }) => {
    used.add(text);
    // The sources are English; only the built-in sample house is Czech.
    if (czech.test(text) && file !== "runtime/mock-provider.js" && !ownNames.includes(text)) problems.push(file + ": Czech text " + JSON.stringify(text));
    return translated;
  }).map(({ text }) => text);
  for (const [, constants] of lookedUp[file] ? [...source.matchAll(new RegExp(lookedUp[file], "g"))] : [])
    required.push(...(file.endsWith("forecast.js") && constants.includes("[[") ? [...constants.matchAll(/"([^"]*)"\]/g)].map(match => match[1]) : [...constants.matchAll(/"([^"]*)"/g)].map(match => match[1])));
  for (const text of required) if (!Object.hasOwn(known, text)) problems.push(file + ": no Czech version of " + JSON.stringify(text));
}

// Names of elements and the texts of new elements; descriptions only serve editors of the JSON files.
function schemaTexts(value, inDefault = false) {
  if (Array.isArray(value)) return value.flatMap(item => schemaTexts(item, inDefault));
  if (!value || typeof value !== "object") return [];
  return Object.entries(value).flatMap(([key, item]) => typeof item !== "string" ? schemaTexts(item, inDefault || key === "default")
    : ["title", "category"].includes(key) || inDefault && ["label", "text", "description", "placeholder", "alt", "empty", "on", "off"].includes(key) ? [item] : []);
}
const schemaSource = await read("runtime/schema.json");
if (czech.test(schemaSource)) problems.push("runtime/schema.json: Czech text");
for (const text of schemaTexts(JSON.parse(schemaSource).$defs)) {
  used.add(text);
  if (!Object.hasOwn(all, text)) problems.push("runtime/schema.json: no Czech version of " + JSON.stringify(text));
}

const values = text => [...text.matchAll(/\{\d+\}/g)].map(match => match[0]).sort().join();
for (const [name, texts] of [["runtime", runtimeTexts], ["designer", designerTexts]]) {
  for (const [key, value] of Object.entries(texts)) {
    const problem = text => problems.push(name + "/texts-cs.js: " + text + " " + JSON.stringify(key));
    if (!used.has(key)) problem("unused");
    if (name === "designer" && Object.hasOwn(runtimeTexts, key) && runtimeTexts[key] !== value) problem("two Czech versions of");
    const english = key.split("##")[0].split("|"), translated = value.split("|");
    if (![1, 2].includes(english.length) || translated.length !== (english.length === 2 ? 3 : 1)) problem("wrong number of forms in");
    for (const variant of [...english, ...translated]) if (values(variant) !== values(english[0])) problem("other values in");
    for (const variant of translated) if (/^\s/.test(key) !== /^\s/.test(variant) || /\s$/.test(key) !== /\s$/.test(variant)) problem("other spaces around");
  }
}
assert.deepEqual(problems, []);

// The texts themselves.
assert.equal(tr("Group##verb"), "Group");
assert.equal(tr("{0} component|{0} components", 1), "1 component");
assert.equal(tr("{0} component|{0} components", 12), "12 components");
assert.equal(tr("Comparing {0}…", "$& {1}"), "Comparing $& {1}…");
assert.equal(tr("Left|Right"), "Left|Right");
assert.equal(translate("cs", "Not translated {0}", 5), "Not translated 5");
setLanguage("cs");
assert.equal(tr("Group##verb"), "Seskupit");
assert.deepEqual([1, 3, 5, 0].map(count => tr("{0} component|{0} components", count)), ["1 komponenta", "3 komponenty", "5 komponent", "0 komponent"]);
assert.equal(webText({ language: "en" }, "Yes"), "Yes", "the web keeps its language in any editor");
setLanguage("de");
assert.equal(tr("Save"), "Save");
assert.equal(webText({}, "Yes"), "Ano", "a web without the key is older than the key");
assert.deepEqual(webContent({ language: "cs" }, { type: "place", title: "New panel", children: [] }), { type: "place", title: "Nový panel", children: [] });
console.log("Designer: texts PASS (" + Object.keys(all).length + " texts, English and Czech)");
