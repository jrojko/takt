import { test } from "node:test";
import assert from "node:assert/strict";
import * as fs from "node:fs";
import * as path from "node:path";
import * as vm from "node:vm";
import { performance } from "node:perf_hooks";
import { readGraph, sites } from "../../src/takt/graphData";
import * as model from "../../src/webview/model";

const { projectView, entryProcesses }: any = model;
const projectId = path.join(__dirname, "graph.taktproj");
const source = { file: path.join(__dirname, "graph.takt"), start: { line: 0, character: 0 }, end: { line: 0, character: 1 } };
const instance = (id, instancePath): any => ({ id, kind: "instance", name: instancePath, instancePath, type: "Room" });
const member = (id, instanceId, kind): any => ({ id, kind, name: id, instanceId, source, declarationId: kind });
const edge = (id, from, to, kind, extra = {}): any => ({ id, from, to, kind, source, synchronous: kind !== "contains", ...extra });
const fixture = (): any => ({
  schemaVersion: 1, revision: "revision", projectId, analysis: { status: "complete" },
  files: [], diagnostics: [], depthResults: [],
  nodes: [instance("root", "Main"), instance("a", "Main.a"), instance("b", "Main.b"),
    member("emit", "a", "method"), member("event", "a", "event"), member("handler", "b", "handler")],
  edges: [
    edge("childA", "root", "a", "contains"), edge("childB", "root", "b", "contains"),
    edge("methodA", "a", "emit", "contains"), edge("eventA", "a", "event", "contains"),
    edge("handlerB", "b", "handler", "contains"), edge("send", "emit", "event", "emit"),
    edge("bind", "event", "handler", "handler"),
    edge("back", "handler", "emit", "call", { conditional: true, siteId: "place" }),
    edge("alternative", "handler", "emit", "call", { conditional: true, siteId: "place" }),
  ],
  entryPoints: [{ nodeId: "emit" }],
  cycles: [{ id: "cycle:one", nodeIds: ["emit", "event", "handler"], edgeIds: ["send", "bind", "back"], potential: true }],
});
const options = (changes = {}): any => ({ view: "instances", direction: "both", scope: "", levels: 3, search: "",
  nodeKind: "", edgeKind: "", highlight: "", focus: [], expanded: {}, ...changes });

test("reader rejects an incompatible graph and preserves compiler call sites", () => {
  const graph = fixture();
  assert.throws(() => readGraph(JSON.stringify({ ...graph, schemaVersion: 2 }), projectId), /schema/i);
  assert.throws(() => readGraph(JSON.stringify(graph), path.join(__dirname, "other.taktproj")), /invalid/i);
  const read = readGraph(JSON.stringify(graph), projectId);
  assert.deepEqual(sites(read.incoming.get("emit")).map(edge => edge.id), ["methodA", "back"]);
});

test("collapsed instances retain aggregated links and expanding restores individual nodes", () => {
  const graph = fixture();
  const collapsed = projectView(graph, options());
  assert.deepEqual(collapsed.nodes.map(node => node.id), ["root", "a", "b"]);
  assert.ok(collapsed.hidden.get("a").includes("send"));
  assert.deepEqual(collapsed.edges.find(edge => edge.from === "b" && edge.to === "a").ids, ["back", "alternative"]);
  const expanded = projectView(graph, options({ expanded: { a: true, b: true } }));
  assert.ok(expanded.nodes.some(node => node.id === "event"));
  assert.ok(expanded.edges.some(edge => edge.ids.includes("send")));
  assert.deepEqual(graph.cycles[0].edgeIds, ["send", "bind", "back"]);
});

test("task enable and disable edges appear in call views but stay out of synchronous cycles", () => {
  const graph = fixture();
  graph.edges.push(
    { id: "enable", from: "emit", to: "handler", kind: "taskEnable", synchronous: false },
    { id: "disable", from: "handler", to: "emit", kind: "taskDisable", synchronous: false });
  const calls = projectView(graph, options({ view: "calls", expanded: { a: true, b: true } }));
  assert.ok(calls.edges.some(edge => edge.kind === "taskEnable"));
  assert.ok(calls.edges.some(edge => edge.kind === "taskDisable"));
  const cycles = projectView(graph, options({ view: "cycles", highlight: "cycle:one" }));
  assert.ok(cycles.edges.every(edge => edge.kind !== "taskEnable" && edge.kind !== "taskDisable"));
  const execution = projectView(graph, options({ view: "execution", entry: "emit" }));
  assert.ok(execution.edges.every(edge => edge.kind !== "taskEnable" && edge.kind !== "taskDisable"));
});

test("one entry choice preserves all process labels for a multiply registered method", () => {
  const processes = entryProcesses([
    { nodeId: "cycle", process: "P 0" },
    { nodeId: "restart", process: "P 62" },
    { nodeId: "restart", process: "P 63" },
    { nodeId: "restart", process: "P 63" },
  ]);
  assert.deepEqual([...processes.keys()], ["cycle", "restart"]);
  assert.deepEqual([...processes.get("restart")], ["P 62", "P 63"]);
});

test("cycle highlighting, direction and traversal limits use original execution edges", () => {
  const graph = fixture();
  const cycle = projectView(graph, options({ view: "cycles", highlight: "cycle:one" }));
  assert.deepEqual(cycle.edges.filter(edge => edge.highlight).flatMap(edge => edge.ids), ["send", "bind", "back"]);
  const forward = projectView(graph, options({ view: "calls", direction: "outgoing", levels: 1 }));
  assert.deepEqual(forward.nodes.map(node => node.id), ["emit", "event"]);
  const backwards = projectView(graph, options({ view: "calls", direction: "incoming", levels: 1 }));
  assert.deepEqual(backwards.nodes.map(node => node.id), ["emit", "handler"]);
});

test("root context bounds a graph with thousands of nodes", t => {
  const count = 5_000;
  const nodes = Array.from({ length: count }, (_, id) => member(String(id), undefined, "method"));
  const edges = nodes.slice(1).map((node, i) => edge(node.id, String(i), node.id, "call"));
  const graph = { nodes, edges, entryPoints: [{ nodeId: "0" }], cycles: [], depthResults: [] };
  const started = performance.now();
  const result = projectView(graph, options({ view: "calls", direction: "outgoing", levels: 2 }));
  t.diagnostic(`5,000-node context projection took ${(performance.now() - started).toFixed(1)} ms`);
  assert.deepEqual(result.nodes.map(node => node.id), ["0", "1", "2"]);
  assert.equal(result.edges.length, 2);
});

import { layoutDependencyView } from "../../src/webview/layout";
test("component layout nests children, preserves individual reference ports and hides calls by default", () => {
  const graph = fixture();
  graph.nodes.push({ id: "io", kind: "storage", name: "Output" });
  graph.edges.push(edge("r1", "a", "io", "reference", { siteId: "Main.a.first", synchronous: false }),
    edge("r2", "a", "io", "reference", { siteId: "Main.a.second", synchronous: false }));
  const view = projectView(graph, options({ structuralOnly: true }));
  assert.equal(view.edges.some(e => e.kind === "call"), false);
  assert.equal(view.edges.filter(e => e.kind === "reference").length, 2);
  const layout = layoutDependencyView(view, true);
  const root = layout.positions.get("root"), a = layout.positions.get("a");
  assert.equal(root.group, true);
  assert.ok(a.x > root.x && a.y > root.y && a.x + a.width < root.x + root.width);
  assert.deepEqual(layout.ports.get("a").map(layout.portLabel), ["first", "second"]);
  assert.equal(layout.routes.length, 2);
  assert.ok(layout.routes.every(r => !r.d.includes("NaN") && r.d.includes(" H ")));
});
test("computed input bindings retain their port labels in the structural view", () => {
  const graph = fixture();
  graph.edges.push(edge("input", "b", "emit", "computedInput", { siteId: "Main.b.button", synchronous: false }));
  const view = projectView(graph, options({ structuralOnly: true }));
  const layout = layoutDependencyView(view, true);
  assert.deepEqual(layout.ports.get("b").map(layout.portLabel), ["button"]);
  assert.equal(layout.routes.find(route => route.edge.kind === "computedInput").port, true);
});
test("explicit expansion includes methods in the structural view", () => {
  const view = projectView(fixture(), options({ structuralOnly: true, expanded: { a: true } }));
  assert.ok(view.nodes.some(n => n.id === "emit"));
  assert.ok(view.edges.every(e => e.kind === "contains"));
  assert.equal(layoutDependencyView(view,true).parent.get("emit"),"a");
});
test("layout supports cycles and self calls without invalid coordinates", () => {
  const view = projectView(fixture(), options({view:"cycles"}));
  view.edges.push({from:"emit",to:"emit",kind:"call",ids:["self"]});
  const layout=layoutDependencyView(view,false);
  assert.equal(layout.routes.length,view.edges.length);
  assert.ok(layout.routes.every(r=>!r.d.includes("NaN")));
});

import {buildElkGraph,layoutWithElk} from "../../src/webview/elkLayout";
test('ELK input retains containment and reference port identity',()=>{
  const graph=fixture();graph.edges.push(edge('r','a','b','reference',{siteId:'Main.a.target',synchronous:false}));
  const view=projectView(graph,options({structuralOnly:true}));
  const {root}=buildElkGraph(view,true);const main=root.children.find(n=>n.id==='root');
  const a=main.children.find(n=>n.id==='a');assert.equal(a.ports.length,1);
  assert.deepEqual(main.edges[0].sources,[a.ports[0].id]);assert.deepEqual(main.edges[0].targets,['b']);
});
test('ELK adapter converts nested coordinates and routes from a simulated result',async()=>{
  const graph=fixture();graph.edges.push(edge('r','a','b','reference',{siteId:'Main.a.target',synchronous:false}));
  const view=projectView(graph,options({structuralOnly:true}));
  const layout=await layoutWithElk(view,true,{async layout(root){
    root.width=800;root.height=500;const main=root.children[0];main.x=30;main.y=40;
    main.children.forEach((n,i)=>{n.x=20+i*300;n.y=60;});
    main.edges[0].sections=[{startPoint:{x:180,y:113},bendPoints:[{x:250,y:113},{x:250,y:90}],endPoint:{x:320,y:90}}];return root;
  }});
  assert.equal(layout.positions.get('a').x,50);assert.equal(layout.positions.get('a').y,100);
  assert.match(layout.routes[0].d,/^M 210 153 L 280 153/);assert.equal(layout.portGeometry.size,1);
});
const ELK = require("elkjs/lib/elk.bundled.js");
test('real ELK integration with compound graph and cross-container references',async()=>{
  const graph=fixture();graph.nodes.push({id:'io',kind:'storage',name:'Output'});graph.edges.push(edge('r','a','io','reference',{siteId:'Main.a.target',synchronous:false}));
  const view=projectView(graph,options({structuralOnly:true}));const elk=new ELK();const layout=await layoutWithElk(view,true,elk);assert.equal(layout.positions.size,view.nodes.length);assert.equal(layout.routes.length,1);assert.ok(!layout.routes[0].d.includes('NaN'));
});

test('E09.7 types aggregate concrete instances and retain original edge identities',()=>{
  const g=fixture(); g.nodes[0].type='Main';
  const v=projectView(g,options({view:'types'}));
  const room=v.nodes.find(n=>n.name==='Room');
  assert.deepEqual(room.instanceIds,['a','b']);
  assert.deepEqual(v.edges.find(e=>e.from==='view:type:Main'&&e.to===room.id).ids,['childA','childB']);
  assert.ok(v.edges.some(e=>e.from===room.id&&e.to===room.id&&e.ids.includes('back')));
  assert.equal(v.edges.some(e=>e.highlight),false);
  assert.equal(layoutDependencyView(v,false).positions.size,v.nodes.length);
});
test('E09.7 impact both does not traverse siblings of incoming callers',()=>{
  const g=fixture();
  g.nodes.push(member('caller','a','method'),member('sibling','a','method'),member('after','b','method'));
  g.edges=[edge('1','caller','emit','call'),edge('2','caller','sibling','call'),edge('3','emit','after','call'),edge('4','a','emit','contains')];
  const v=projectView(g,options({view:'impact',focus:['emit'],direction:'both'}));
  assert.deepEqual(new Set(v.nodes.map(n=>n.id)),new Set(['caller','emit','after']));
  assert.equal(v.edges.length,2);
});
test('E09.7 execution honors entry and direction, excludes structural edges and reports opaque nodes',()=>{
  const g=fixture();g.nodes.push({...member('other','a','method'),opaque:true});
  g.edges.push(edge('otherCall','emit','other','indirectCall',{possible:true}));
  const v=projectView(g,options({view:'execution',entry:'emit',direction:'incoming',levels:1}));
  assert.deepEqual(new Set(v.nodes.map(n=>n.id)),new Set(['emit','event','other']));
  assert.equal(v.trace.opaque,1);assert.equal(v.trace.reachable,3);
  assert.equal(v.edges.find(e=>e.ids.includes('otherCall')).dashed,true);
});

test('all graph views produce complete built-in and browser-bundled ELK geometry', async () => {
  const bundle = require.resolve("elkjs/lib/elk.bundled.js");
  const browser = vm.createContext({ setTimeout, clearTimeout });
  browser.self = browser;
  browser.window = browser;
  vm.runInContext(fs.readFileSync(bundle, "utf8"), browser, { filename: bundle });
  const engine = new browser.ELK();
  const browserParse = vm.runInContext("JSON.parse", browser);
  const browserEngine = { layout: input => engine.layout(browserParse(JSON.stringify(input))) };
  const cases = [
    ['instances', options({ structuralOnly: true })],
    ['calls', options({ view: 'calls', expanded: { a: true, b: true } })],
    ['events', options({ view: 'events', expanded: { a: true, b: true } })],
    ['cycles', options({ view: 'cycles', highlight: 'cycle:one' })],
    ['types', options({ view: 'types' })],
    ['execution', options({ view: 'execution', entry: 'emit', levels: 3 })],
    ['impact', options({ view: 'impact', focus: ['emit'], direction: 'both', levels: 3 })],
  ];
  const graph = fixture();
  graph.nodes.forEach(node => { if (node.kind === 'instance') node.type ||= 'Room'; });
  for (const [name, viewOptions] of cases) {
    const view = projectView(graph, viewOptions);
    assert.ok(view.nodes.length > 0, `${name} should contain nodes`);
    const builtIn = layoutDependencyView(view, name === 'instances');
    const laidOutEdges = name === 'instances' ? view.edges.filter(edge => edge.kind !== 'contains') : view.edges;
    assert.equal(builtIn.positions.size, view.nodes.length, `${name} built-in nodes`);
    assert.equal(builtIn.routes.length, laidOutEdges.length, `${name} built-in edges`);
    assert.ok([...builtIn.positions.values()].every(p => Number.isFinite(p.x) && Number.isFinite(p.y)), `${name} built-in coordinates`);
    const elk = await layoutWithElk(view, name === 'instances', browserEngine);
    assert.equal(elk.positions.size, view.nodes.length, `${name} ELK nodes`);
    assert.equal(elk.routes.length, laidOutEdges.length, `${name} ELK edges`);
    assert.ok(elk.routes.every(route => !route.d.includes('NaN')), `${name} ELK routes`);
  }
});

test('Type Graph retains compiler-declared interface relations and members', () => {
  const graph = fixture();
  graph.nodes = [
    { id: 'type:Controller', kind: 'type', name: 'Controller', type: 'Controller', memberIds: [] },
    { id: 'type:IController', kind: 'type', name: 'IController', type: 'IController', memberIds: [] },
    { id: 'method:Controller.Takt', kind: 'method', name: 'Takt', type: 'Controller' },
    { id: 'instance:Main.controller', kind: 'instance', name: 'Main.controller', instancePath: 'Main.controller', type: 'Controller', template: false },
  ];
  graph.edges = [
    edge('implements', 'type:Controller', 'type:IController', 'implements', { synchronous: false }),
    edge('declares', 'type:Controller', 'method:Controller.Takt', 'contains', { synchronous: false }),
  ];
  graph.entryPoints = [{ nodeId: 'method:Controller.Takt' }];
  const view = projectView(graph, options({ view: 'types' }));
  assert.deepEqual(view.nodes.map(node => node.id), ['view:type:Controller', 'view:type:IController']);
  assert.deepEqual(view.edges.map(edge => [edge.kind, edge.ids]), [['implements', ['implements']]]);
  assert.deepEqual(view.nodes.find(node => node.id === 'view:type:Controller').memberIds,
    ['type:Controller', 'method:Controller.Takt', 'instance:Main.controller']);
});
