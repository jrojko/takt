import assert from "node:assert/strict";
import { test } from "node:test";
import { formatSt, maskSt, parseSt } from "../../src/st/symbols";

const source = `(* header (* nested *) PROGRAM no *)
TYPE
  // The mode
  // of a pump
  Mode : (Off, Auto := 5, Manual);
  Level : INT (0..100);
  Point : STRUCT
    x, y : REAL; // position
    name : STRING[20] := 'a;b';
  END_STRUCT;
END_TYPE

VAR_GLOBAL CONSTANT
  Limit : INT := 10;
END_VAR

FUNCTION_BLOCK Pump
VAR_INPUT
  run : BOOL; (* start *)
END_VAR
VAR_OUTPUT
  speed AT %QW4 : INT;
END_VAR
VAR timer : TON; END_VAR
{ASM}
 LD run ; PROGRAM Fake
{END_ASM}
END_FUNCTION_BLOCK

FUNCTION Add : INT
VAR_INPUT a : INT; b : INT; END_VAR
  Add := a + b;
END_FUNCTION

program Main
VAR p : Pump; points : ARRAY[1..3] OF Point; END_VAR
  p(run := TRUE);
END_PROGRAM
`;

test("finds programs, blocks, functions, types and globals", () => {
  const units = parseSt(source);
  assert.deepEqual(units.map(unit => [unit.kind, unit.name]), [["type", "Mode"], ["type", "Level"], ["type", "Point"], ["globals", "VAR_GLOBAL"],
    ["functionBlock", "Pump"], ["function", "Add"], ["program", "Main"]]);
  const [mode, level, point, globals, pump, add, main] = units;
  assert.deepEqual(mode.values.map(item => item.name), ["Off", "Auto", "Manual"]);
  assert.equal(mode.comment, "The mode\nof a pump");
  assert.equal(level.type, "INT (0..100)");
  assert.deepEqual(point.variables.map(item => [item.name, item.type, item.comment]), [["x", "REAL", "position"], ["y", "REAL", "position"], ["name", "STRING[20]", ""]]);
  assert.deepEqual(globals.variables.map(item => item.name), ["Limit"]);
  assert.deepEqual(pump.variables.map(item => [item.section, item.name, item.type]), [["VAR_INPUT", "run", "BOOL"], ["VAR_OUTPUT", "speed", "INT"], ["VAR", "timer", "TON"]]);
  assert.equal(pump.variables[0].comment, "start");
  assert.equal(add.type, "INT");
  assert.equal(main.variables[1].type, "ARRAY[1..3] OF Point");
  for (const unit of units) {
    if (unit.kind !== "globals") assert.equal(source.slice(unit.at.start, unit.at.end), unit.name);
    for (const item of [...unit.variables, ...unit.values]) assert.equal(source.slice(item.at.start, item.at.end), item.name);
  }
});

test("an unfinished source gives what it has", () => {
  assert.deepEqual(parseSt("PROGRAM Main\nVAR a : INT; b : ").map(unit => [unit.name, unit.variables.map(item => item.name)]), [["Main", ["a"]]]);
  for (let i = 0; i <= source.length; i += 7) parseSt(source.slice(0, i));
  assert.deepEqual(parseSt(""), []);
});

test("the mask keeps offsets and lines", () => {
  const masked = maskSt(source);
  assert.equal(masked.length, source.length);
  assert.equal(masked.split("\n").length, source.split("\n").length);
  assert.ok(!masked.includes("Fake") && !masked.includes("header") && masked.includes("Pump"));
  assert.equal(maskSt("a := '$'x' + 1;"), "a :=       + 1;");
});

test("the formatter changes only the case of keywords and spaces at the end of lines", () => {
  const text = "if x.if and Name then // if x  \r\n  s := 'if'; \r\nend_if;\r\n";
  let result = text;
  for (const edit of formatSt(text).reverse()) result = result.slice(0, edit.start) + edit.text + result.slice(edit.end);
  assert.equal(result, "IF x.if AND Name THEN // if x\r\n  s := 'if';\r\nEND_IF;\r\n");
  assert.deepEqual(formatSt(result), []);
});
