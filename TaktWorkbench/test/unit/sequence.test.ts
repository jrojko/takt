import { test } from "node:test";
import assert from "node:assert/strict";
import * as path from "node:path";
import { projectSequence } from "../../src/webview/sequenceModel";
import { renderSequence } from "../../src/webview/sequenceRender";
import { readGraph } from "../../src/takt/graphData";

const interaction = (siteId, label = ""): any => ({ kind: "interaction", label, siteId });
const handler = (edgeId, label): any => ({ kind: "interaction", label, edgeIds: [edgeId] });
const block = (kind, label, ...steps): any => ({ kind, label, steps });
const fixture = (): any => ({
  schemaVersion: 1, projectId: path.join(__dirname, "Main.taktproj"), revision: "sample",
  analysis: { status: "complete" }, entryPoints: [{ nodeId: "root" }], cycles: [], depthResults: [], diagnostics: [], files: [],
  nodes: [
    { id: "root", kind: "method", name: "Takt", declarationId: "D:Takt", instanceId: "main", instancePath: "Main" },
    { id: "first", kind: "method", name: "First", declarationId: "D:First", instanceId: "main", instancePath: "Main" },
    { id: "event", kind: "event", name: "Changed", instanceId: "main", instancePath: "Main" },
    { id: "handler1", kind: "handler", name: "Handler 1", declarationId: "D:H1", instanceId: "main", instancePath: "Main" },
    { id: "handler2", kind: "handler", name: "Handler 2", declarationId: "D:H2", instanceId: "main", instancePath: "Main" },
    { id: "a", kind: "method", name: "A.Takt", instanceId: "A", instancePath: "Main.A" },
    { id: "b", kind: "stFunction", name: "External", opaque: true },
  ],
  // Deliberately unsorted. The order comes exclusively from sequenceBodies.
  edges: [
    { id: "h2", from: "event", to: "handler2", kind: "handler", synchronous: true, conditional: true },
    { id: "e", from: "root", to: "event", kind: "emit", siteId: "emit", synchronous: true },
    { id: "a", from: "root", to: "a", kind: "indirectCall", siteId: "dispatch", synchronous: true, possible: true },
    { id: "b", from: "root", to: "b", kind: "indirectCall", siteId: "dispatch", synchronous: true, possible: true },
    { id: "f", from: "root", to: "first", kind: "call", siteId: "first", synchronous: true },
    { id: "h1", from: "event", to: "handler1", kind: "handler", synchronous: true },
    { id: "recursive", from: "first", to: "root", kind: "call", siteId: "recursive", synchronous: true },
  ],
  sequenceBodies: [
    { ownerId: "D:Takt", steps: [interaction("first"), block("choice", "If",
      block("branch", "Condition true", interaction("emit")),
      block("branch", "Condition false", block("loop", "For each element", interaction("dispatch"))))] },
    { ownerId: "D:First", steps: [interaction("recursive")] },
    { ownerId: "D:H1", steps: [] },
    { ownerId: "D:H2", steps: [] },
    { ownerId: "event", steps: [handler("h1", ""), handler("h2", "If no previous handler consumed the event")] },
  ],
});

const expandDispatch = { expandedTargets: [JSON.stringify(["root", "dispatch"])] };

test("native task activation appears as a note without expanding the task", () => {
  const graph = fixture();
  graph.edges.push({ id: "enable", from: "root", to: "a", kind: "taskEnable", synchronous: false });
  const label = "Tasks.Work.Enable() · P10 scheduling";
  graph.sequenceBodies[0].steps = [{ kind: "note", label }];
  const diagram = projectSequence(graph, "root", 5);
  assert.ok(diagram.rows.some(row => row.kind === "note" && row.label === label));
  assert.ok(!diagram.rows.some(row => row.kind === "message"));
  assert.deepEqual(diagram.lanes.map(lane => lane.id), ["main"]);
});

test("sequence uses compiler order, preserves loops and shows dispatch targets as alternatives", () => {
  const diagram = projectSequence(fixture(), "root", 5, expandDispatch);
  assert.deepEqual(diagram.rows.filter(row => row.kind === "message").map(row => row.edgeId),
    ["f", "recursive", "e", "h1", "h2", "a", "b"]);
  assert.deepEqual(diagram.rows.filter(row => row.kind === "open").map(row => row.frameKind),
    ["choice", "branch", "branch", "loop", "choice", "branch", "branch"]);
  assert.equal(diagram.rows.find(row => row.edgeId === "h2").conditional, true);
  assert.ok(diagram.rows.some(row => row.label?.includes("consumed")));
  assert.ok(diagram.rows.some(row => row.label?.includes("Recursion")));
  assert.ok(diagram.rows.some(row => row.label?.includes("Opaque target")));
  assert.deepEqual(diagram.lanes.map(lane => lane.id), ["main", "A", "b"]);
});

test("collapsed dispatch keeps all possible edges and can expand the concrete target lanes", () => {
  const graph = fixture();
  graph.sequenceBodies[0].steps[1].steps[1].steps[0].steps[0].label = "selected.Takt(42)";
  const collapsed = projectSequence(graph, "root", 5);
  const control = collapsed.rows.find(row => row.kind === "dispatch");
  assert.equal(control.label, "selected.Takt(42) · 2 possible targets");
  assert.equal(control.expanded, false);
  assert.ok(collapsed.edges.some(edge => edge.ids[0] === "a"));
  assert.deepEqual(collapsed.lanes.map(lane => lane.id), ["main"]);
  const expanded = projectSequence(graph, "root", 5, { expandedTargets: [control.id] });
  assert.ok(expanded.rows.some(row => row.kind === "open" && row.label === "Main.A · A.Takt"));
  assert.ok(expanded.rows.some(row => row.kind === "message" && row.label === "indirectCall · selected.Takt(42)"));
  graph.edges = graph.edges.filter(edge => edge.id !== "b");
  assert.ok(projectSequence(graph, "root", 5).rows.some(row => row.kind === "dispatch" &&
    row.label === "selected.Takt(42) · 1 possible target"));
  assert.ok(projectSequence(graph, "root", 5, expandDispatch).rows.some(row => row.frameKind === "phase" &&
    row.label === "Main.A · A.Takt"));
});

test("hide empty branches preserves calls and exits, including exits inside nested branches", () => {
  const graph = fixture();
  graph.sequenceBodies[0].steps = [block("choice", "If · flag",
    block("branch", "empty", block("choice", "If · other", block("branch", "empty nested"))),
    block("branch", "with exit", block("choice", "If · done",
      block("branch", "returning", { kind: "return", label: "return;" }))),
    block("branch", "with call", interaction("first", "First()")))];
  const all = projectSequence(graph, "root", 1);
  assert.ok(all.rows.some(row => row.label === "empty nested"));
  const filtered = projectSequence(graph, "root", 1, { hideEmptyBranches: true });
  assert.ok(!filtered.rows.some(row => ["empty", "empty nested", "If · other"].includes(row.label)));
  assert.ok(filtered.rows.some(row => row.kind === "exit" && row.lane === "main"));
  assert.ok(filtered.rows.some(row => row.kind === "message" && row.label === "call · First()"));
  assert.ok(filtered.rows.some(row => row.kind === "returnMessage"));
});

test("event start and expansion depth preserve dispatch messages without expanding callee bodies", () => {
  const diagram = projectSequence(fixture(), "event", 0);
  assert.deepEqual(diagram.edges.map(edge => edge.ids[0]), ["h1", "h2"]);
  assert.equal(diagram.rows.filter(row => row.kind === "message").length, 2);
  assert.ok(diagram.rows.some(row => row.kind === "returnMessage"));

  const unordered = fixture();
  unordered.sequenceBodies[4].steps = [{ kind: "unordered", label: "Handler order is unspecified", edgeIds: ["h2", "h1"] }];
  const unorderedDiagram = projectSequence(unordered, "event", 0);
  assert.deepEqual(unorderedDiagram.rows.filter(row => row.kind === "open").map(row => row.frameKind),
    ["unordered", "phase", "phase"]);
});

test("condition text is presentation only and call bodies can expand independently", () => {
  const graph = fixture();
  graph.sequenceBodies[0].steps = [
    interaction("first", "zone.IsOn()"),
    { ...block("choice", "If", block("branch", "Then",
      { kind: "continue", label: "Continue" }, { kind: "break", label: "Break" })), condition: "zone.IsOn()" },
  ];
  const collapsed = projectSequence(graph, "root", 0);
  const call = collapsed.rows.find(row => row.kind === "message");
  assert.equal(call.expansion.expanded, false);
  assert.equal(collapsed.rows.filter(row => row.kind === "message").length, 1);
  assert.ok(collapsed.rows.some(row => row.kind === "open" && row.label === "If · zone.IsOn()"));
  assert.deepEqual(collapsed.rows.filter(row => row.kind === "transfer").map(row => row.transfer), ["continue", "break"]);
  const expanded = projectSequence(graph, "root", 0, { callOverrides: { [call.expansion.id]: true } });
  assert.deepEqual(expanded.rows.filter(row => row.kind === "message").map(row => row.edgeId), ["f", "recursive"]);
  assert.equal(expanded.rows.find(row => row.edgeId === "recursive").expansion, undefined);
  const collapsedOverride = projectSequence(graph, "root", 5, { callOverrides: { [call.expansion.id]: false } });
  assert.deepEqual(collapsedOverride.rows.filter(row => row.kind === "message").map(row => row.edgeId), ["f"]);
});

test("sequence reader rejects dangling compiler interactions and accepts old snapshots", () => {
  const data = fixture();
  assert.equal(readGraph(JSON.stringify(data), data.projectId).data.sequenceBodies.length, 5);
  data.sequenceBodies[4].steps[0].edgeIds = ["missing"];
  assert.throws(() => readGraph(JSON.stringify(data), data.projectId), /sequence/);
  delete data.sequenceBodies;
  assert.equal(projectSequence(readGraph(JSON.stringify(data), data.projectId).data, "root", 2).lanes.length, 0);
});

test("SVG renders temporal rows, branch frames and navigable source messages", () => {
  function draw(tag, attributes, parent?) {
    const result = { tag, attributes, children: [], listeners: {},
      setAttribute(key, value) { this.attributes[key] = value; },
      addEventListener(key, callback) { this.listeners[key] = callback; },
    };
    parent?.children.push(result);
    return result;
  }
  function* traverse(node) {
    yield node;
    for (const child of node.children) yield* traverse(child);
  }
  const scene = draw("g", {});
  const graph = fixture();
  graph.sequenceBodies[0].steps.push({ kind: "return", label: "return;" });
  const diagram = projectSequence(graph, "root", 4, expandDispatch);
  const navigations = [];
  const toggled = [];
  const calls = [];
  const bounds = renderSequence(scene, diagram, draw, (...args) => navigations.push(args), false, id => toggled.push(id),
    (id, _event, expanded) => calls.push({ id, expanded }));
  const shapes = [...traverse(scene)];
  const lifelines = shapes.filter(shape => shape.attributes.class === "sequence-lifeline");
  assert.equal(lifelines.length, 3);
  assert.ok(lifelines.every(lane => lane.attributes.y2 < bounds.height));
  assert.ok(shapes.some(shape => shape.attributes["data-frame-kind"] === "loop"));
  const messages = shapes.filter(shape => shape.attributes.class?.startsWith("sequence-message"));
  assert.equal(messages.length, 14);
  messages[0].listeners.dblclick();
  assert.deepEqual(navigations, [["f", true]]);
  assert.ok(shapes.some(shape => shape.attributes.class === "sequence-exit" && shape.children[0].tag === "rect"));
  const dispatch = shapes.find(shape => shape.attributes.class === "sequence-dispatch");
  assert.equal(dispatch.attributes["aria-expanded"], true);
  dispatch.listeners.click();
  assert.deepEqual(toggled, expandDispatch.expandedTargets);
  const callToggle = shapes.find(shape => shape.attributes.class?.includes("sequence-call-toggle"));
  callToggle.listeners.click({ type: "click" });
  assert.deepEqual(calls, [{ id: JSON.stringify(["root", "f"]), expanded: true }]);
});

test("compact mode hides empty else-if chains but retains unresolved interactions", () => {
  const graph = fixture();
  graph.sequenceBodies[0].steps = [block("choice", "If", block("branch", "Then"),
    block("elseIf", "Else if", block("branch", "Then"))), interaction("unknown", "Unknown()")];
  const diagram = projectSequence(graph, "root", 1, { hideEmptyBranches: true });
  assert.ok(!diagram.rows.some(row => row.kind === "open"));
  assert.ok(diagram.rows.some(row => row.label === "Unresolved interaction · Unknown()"));
});
