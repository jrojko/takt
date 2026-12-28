import { t } from "./l10n";
import { layoutWithElk } from "./elkLayout";
import { layoutDependencyView } from "./layout";
import { entryProcesses as processesOf, projectView } from "./model";
import { projectSequence } from "./sequenceModel";
import { renderSequence } from "./sequenceRender";

/** ELK.js is a separate unmodified file of the package (THIRD-PARTY-NOTICES.md). */
declare const ELK: any;
declare function acquireVsCodeApi(): { postMessage(message: unknown): void; getState(): any; setState(state: unknown): void };

const vscode = acquireVsCodeApi();
const $ = (id: string): any => document.getElementById(id);
const defaults = (): any => ({ view: "instances", engine: "elk", entry: "", focusNode: "", sequenceStart: "",
  hideEmptyBranches: true, expandedTargets: [], callOverrides: {}, structuralOnly: true, direction: "both", scope: "", levels: 2, search: "", nodeKind: "",
  edgeKind: "", highlight: "", focus: [], expanded: {}, selected: undefined });
let options = defaults();
let graph: any;
let nodeIndex = new Map<any, any>();
let entryProcesses = new Map<any, any>();
let project: any;
let stale: any;
let visible: any;
let selected: any;
let bounds: any;
let camera: any;
let pendingFrame: any;
let layoutGeneration = 0;
let fitPending = false;
let elk: any;
let drag: any;
let suppressClick: any;
const svg = $("graph");
const scene = $("scene");
const controls = ["view", "engine", "entry", "focusNode", "sequenceStart", "scope", "direction", "levels", "search", "nodeKind", "edgeKind", "highlight"];

function element(tag, text, parent?): any {
  const node = document.createElement(tag);
  if (text) node.textContent = text;
  parent?.append(node);
  return node;
}

function shape(tag, attributes: any, parent): any {
  const node = document.createElementNS("http://www.w3.org/2000/svg", tag);
  for (const [name, value] of Object.entries(attributes)) node.setAttribute(name, value);
  parent.append(node);
  return node;
}

const describe = node => node.instancePath && node.kind !== "instance" ? `${node.instancePath} · ${node.name}` : node.name;

function choices(control, initial, values) {
  $(control).replaceChildren();
  element("option", initial, $(control)).value = "";
  for (const [value, label] of values) element("option", label, $(control)).value = value;
}

function setChoices() {
  const nodes = graph?.nodes || [];
  entryProcesses = processesOf(graph?.entryPoints || []);
  const entryLabel = id => [describe(nodeIndex.get(id)), [...(entryProcesses.get(id) || [])].join(", ")].filter(Boolean).join(" · ");
  choices("entry", t("All entry points"), [...entryProcesses.keys()].map(id => [id, entryLabel(id)]));
  const sequenceNodes = [...new Set([...entryProcesses.keys(), ...nodes.filter(node =>
    ["event", "method", "function", "handler", "generated"].includes(node.kind)).map(node => node.id)])];
  choices("sequenceStart", t("First entry point"), sequenceNodes.map(id => [id, entryLabel(id)]));
  choices("focusNode", t("Select symbol"), nodes.filter(n=>!["instance","storage"].includes(n.kind)).map(n=>[n.id,describe(n)]));
  choices("scope", t("Project"), nodes.filter(node => node.kind === "instance").map(node => [node.id, node.instancePath]));
  choices("nodeKind", t("All"), [...new Set(nodes.map(node => node.kind))].sort().map(kind => [kind, kind]));
  choices("edgeKind", t("All"), [...new Set((graph?.edges || []).map(edge => edge.kind))].sort().map(kind => [kind, kind]));
  if (!graph) {
    choices("highlight", t("None"), []);
    return;
  }
  const byId = new Map<any, any>(nodes.map(node => [node.id, node]));
  const depths = new Map<any, any>(graph.depthResults.map(result => [result.nodeId, result]));
  choices("highlight", t("None"), [
    ...graph.cycles.map(cycle => [cycle.id, `${cycle.potential ? t("Potential cycle") : t("Cycle")} · ${describe(byId.get(cycle.nodeIds[0]))}`]),
    ...[...depths.values()].map(result => [`depth:${result.nodeId}`,
      `${result.complete ? t("Depth") : t("Known depth")} ${result.knownFrames} / ${result.limit} · ${describe(byId.get(result.nodeId))}`]),
  ]);
}

function syncControls() {
  const trace = ["execution","impact"].includes(options.view);
  const sequence = options.view === "sequence";
  $("entryControl").hidden = options.view !== "execution";
  $("focusControl").hidden = options.view !== "impact";
  $("sequenceControl").hidden = !sequence;
  $("emptyBranchesControl").hidden = !sequence;
  $("hideEmptyBranches").checked = options.hideEmptyBranches;
  $("engine").disabled = sequence;
  $("scope").disabled = trace || sequence;
  $("direction").disabled = options.view === "execution" || sequence;
  $("nodeKind").disabled = options.view === "types" || sequence;
  for (const id of ["search", "edgeKind", "highlight"]) $(id).disabled = sequence;
  $("structureOnly").checked = options.structuralOnly;
  $("structureOnly").disabled = options.view !== "instances";
  for (const id of controls) {
    $(id).value = options[id];
    if ($(id).tagName === "SELECT" && $(id).value !== options[id]) options[id] = $(id).value = "";
  }
}

function applyCamera() {
  if (camera) { svg.setAttribute("viewBox", [camera.x, camera.y, camera.width, camera.height].join(" ")); svg.classList.toggle("overview", svg.clientWidth / camera.width < .65); }
}

function fit() {
  if (!bounds) return;
  const factor = Math.max(1, bounds.width / svg.clientWidth, bounds.height / svg.clientHeight);
  if (!Number.isFinite(factor)) return;
  const width = svg.clientWidth * factor;
  const height = svg.clientHeight * factor;
  camera = { x: (bounds.width - width) / 2, y: (bounds.height - height) / 2, width, height };
  applyCamera();
}

function zoom(factor, x = 0.5, y = 0.5) {
  if (!camera || camera.width * factor < 140 || camera.width * factor > 200000) return;
  camera.x += camera.width * (1 - factor) * x;
  camera.y += camera.height * (1 - factor) * y;
  camera.width *= factor;
  camera.height *= factor;
  applyCamera();
}

function schedule(fitAfter = false) {
  const generation = ++layoutGeneration;
  $("export").disabled = true;
  fitPending ||= fitAfter;
  cancelAnimationFrame(pendingFrame);
  pendingFrame = requestAnimationFrame(async () => {
    if (options.view === "sequence") {
      $("layoutStatus").textContent = t("Sequence layout");
      drawSequence();
      if (fitPending || !camera) fit();
      fitPending = false;
      return;
    }
    const projected = graph ? projectView(graph, options) : undefined;
    const instanceView = options.view === "instances";
    let layout;
    let status = t("Built-in layout");
    if (projected?.nodes.length && options.engine === "elk") {
      try {
        elk ||= new ELK();
        layout = await layoutWithElk(projected, instanceView, elk);
        status = "ELK Layered";
      } catch (error) { status = t("Built-in layout, ELK failed: {0}", error.message); }
    }
    if (generation !== layoutGeneration) return;
    $("layoutStatus").textContent = status;
    draw(projected, layout);
    if (fitPending || !camera) fit();
    fitPending = false;
  });
}

function drawSequence() {
  scene.replaceChildren();
  const root = options.sequenceStart || graph?.entryPoints[0]?.nodeId || graph?.nodes.find(node => node.kind === "event")?.id;
  const diagram = graph && projectSequence(graph, root, options.levels, options);
  visible = diagram && { ...diagram, sequence: true };
  $("export").disabled = !diagram?.lanes.length;
  if (diagram?.lanes.length) {
    bounds = renderSequence(scene, diagram, shape, navigate, stale, (id, event) => {
      if (suppressClick && event.type === "click") return;
      options.expandedTargets = options.expandedTargets.includes(id)
        ? options.expandedTargets.filter(target => target !== id) : [...options.expandedTargets, id];
      save();
      schedule(true);
    }, (id, event, isExpanded) => {
      if (suppressClick && event.type === "click") return;
      options.callOverrides[id] = !isExpanded;
      save();
      schedule();
    });
  }
  else {
    bounds = { width: 680, height: 250 };
    shape("text", { x: 38, y: 100 }, scene).textContent = graph && !graph.sequenceBodies
      ? t("Reanalyze with a compiler that exports structured control flow.")
      : t("Choose an entry point or event to show a potential sequence.");
  }
  drawDetails();
}

function draw(projected, computedLayout?) {
  scene.replaceChildren();
  visible = projected;
  $("export").disabled = !visible?.nodes.length;
  if (!visible?.nodes.length) {
    bounds = { width: 720, height: 250 };
    const message = shape("text", { x: 45, y: 100 }, scene);
    message.textContent = !graph ? t("Analyze a Takt project to show its graph.") :
      options.view === "cycles" && !graph.cycles.length ? t("No synchronous cycle found in the analyzed graph.") : t("No nodes match this view.");
    drawDetails();
    return;
  }

  const layout = computedLayout || layoutDependencyView(visible, options.view === "instances");
  const { positions, routes, ports, portLabel, shortName } = layout;
  bounds = layout.bounds;
  const highlightedNodes = new Set(visible.edges.filter(e => e.highlight).flatMap(e => [e.from,e.to]));
  const groupLayer = shape("g", {}, scene);
  const edgeLayer = shape("g", {}, scene);
  const nodeLayer = shape("g", {}, scene);
  const text = (parent, x, y, value, cls?) => {
    const label = shape("text", { x, y, class: cls || "" }, parent);
    label.textContent = value; return label;
  };
  for (const {edge,d,x,y,port} of routes) {
    const link = shape("g", { class: `link ${edge.kind}${edge.highlight ? " marked" : ""}${edge.dashed ? " dashed" : ""}`, "data-from": edge.from, "data-to": edge.to }, edgeLayer);
    shape("path", { d, "marker-end": "url(#arrow)" }, link);
    const label = text(link,x,y,`${edge.kind}${edge.ids.length > 1 ? ` ×${edge.ids.length}` : ""}`,port ? "edge-label port-edge" : "edge-label");
    label.setAttribute("text-anchor","middle");
    shape("title", {}, link).textContent = edge.siteId || edge.kind;
  }
  for (const node of visible.nodes) {
    const { x, y, width, height, group: container } = positions.get(node.id);
    const group = shape("g", { class: `node ${node.kind}${container ? " container" : ""}${highlightedNodes.has(node.id) ? " marked" : ""}${selected === node.id ? " selected" : ""}`,
      "data-id":node.id, transform: `translate(${x},${y})`, tabindex: 0, role: "button", "aria-label": describe(node) }, container ? groupLayer : nodeLayer);
    shape("rect", { width, height, rx: node.kind === "event" ? 20 : 8, class:"node-body" }, group);
    if (container) shape("path", { d:`M 0 42 H ${width}`, class:"separator" }, group);
    const caption = (node.opaque ? "⚠ " : "") + (options.view === "instances" ? shortName(node) : node.name);
    const name = text(group,12,node.kind === "storage" ? 17 : 20,caption,"node-name");
    if (caption.length * 8 > width-24) { name.setAttribute("textLength",width-24); name.setAttribute("lengthAdjust","spacingAndGlyphs"); }
    const detail = node.kind === "type" ? t("{0} instances", node.instanceIds.length) : node.kind === "instance" ? (node.type || "instance") : [node.kind, node.instancePath].filter(Boolean).join(" · ");
    const subtitle = text(group,12,node.kind === "storage" ? 32 : 36,detail,"subtitle");
    if (detail.length * 6.7 > width-24) { subtitle.setAttribute("textLength",width-24); subtitle.setAttribute("lengthAdjust","spacingAndGlyphs"); }
    for (const [i,e] of (ports.get(node.id)||[]).entries()) {
      const geometry=layout.portGeometry?.get(e);
      const py=geometry?.y ?? 53+i*23, px=geometry?.x ?? width;
      shape("circle",{cx:px,cy:py,r:4,class:"port"},group);
      const label=text(group,px-11,py+4,portLabel(e),"port-label"); label.setAttribute("text-anchor","end");
    }
    shape("title", {}, group).textContent = describe(node);
    const select = () => {
      selected = options.selected = node.id;
      scene.querySelector(".selected")?.classList.remove("selected");
      group.classList.add("selected");
      updateSelection();
      drawDetails();
      save();
    };
    group.addEventListener("click", () => { if (!suppressClick) select(); });
    group.addEventListener("dblclick", () => node.kind === "type" ? navigate(node.memberIds.find(id=>nodeIndex.get(id)?.source)) : navigate(node.id));
    group.addEventListener("keydown", event => {
      if (event.key === "Enter" || event.key === " ") {
        event.preventDefault();
        if (selected === node.id && event.key === "Enter") { if(node.kind === "type") navigate(node.memberIds.find(id=>nodeIndex.get(id)?.source)); else navigate(node.id); }
        else select();
      }
    });
  }
  updateSelection();
  drawDetails();
}

function updateSelection() {
  for (const link of scene.querySelectorAll(".link")) {
    const active = selected && (link.dataset.from === selected || link.dataset.to === selected);
    link.classList.toggle("related", Boolean(active));
  }
}

function navigate(id, edge = false) {
  if (!stale && graph) vscode.postMessage({ type: "navigate", id, edge, revision: graph.revision });
}

const analysisStatus = status => status === "complete" ? t("complete") : status === "incomplete" ? t("incomplete") : status;

function drawDetails() {
  const details = $("details");
  details.replaceChildren();
  if (options.view === "sequence") {
    if (visible?.root) element("h2", describe(visible.root), details);
    element("p", t("Potential synchronous sequence from compiler control flow."), details);
    element("p", t("Use + or − to expand or collapse a call. Branches and dispatch targets are alternatives. Activation bars are schematic, not measured durations."), details);
    if (visible?.root) {
      const rows = visible.rows;
      element("p", t("{0} participants · {1} visible interactions · {2} dispatch sites", visible.lanes.length, rows.filter(r => r.kind === "message").length, rows.filter(r => r.kind === "dispatch").length), details);
      for (const [label, expand] of [[t("Expand visible targets"), true], [t("Collapse all targets"), false]]) {
        const button = element("button", label, details);
        button.addEventListener("click", () => { options.expandedTargets = expand ? [...new Set([...options.expandedTargets, ...rows.filter(r => r.kind === "dispatch").map(r => r.id)])] : []; save(); schedule(true); });
      }
      const reset = element("button", t("Reset call expansion"), details);
      reset.addEventListener("click", () => { options.callOverrides = {}; save(); schedule(true); });
    }
    if (visible?.truncated) element("p", t("Display limit reached. Lower Levels or choose a narrower start."), details);
    if (visible?.root?.source) {
      const button = element("button", t("Go to source"), details);
      button.disabled = stale;
      button.addEventListener("click", () => navigate(visible.root.id));
    }
    return;
  }
  if(visible?.trace){
    const trace=visible.trace;
    element("p", `${t("{0} reachable within level limit · {1} shown · {2} opaque targets", trace.reachable, trace.shown, trace.opaque)} · ${analysisStatus(graph.analysis.status)}`,details);
    for(const id of trace.focus){const d=graph.depthResults.find(r=>r.nodeId===id);if(d)element("p",`${describe(nodeIndex.get(id))}: ${d.complete?t("Depth {0} / {1} frames",d.knownFrames,d.limit):t("Known depth {0} / {1} frames",d.knownFrames,d.limit)}`,details);}
    element("p",t("Potential static reachability; not runtime order or data-flow impact."),details);
  }
  const aggregate=visible?.nodes.find(n=>n.id===selected&&n.kind==="type");
  if(aggregate){
    element("h2",aggregate.name,details);
    const declaration = aggregate.memberIds.map(id => nodeIndex.get(id)).find(node => node?.typeKind);
    element("p", [declaration?.typeKind, t("{0} concrete instances", aggregate.instanceIds.length)].filter(Boolean).join(" · "), details);
    const list=element("ul","",details);
    for(const id of aggregate.memberIds){const n=nodeIndex.get(id);if(!n?.source)continue;const b=element("button",describe(n),element("li","",list));b.disabled=stale;b.addEventListener("click",()=>navigate(id));}
    return;
  }
  const node = nodeIndex.get(selected);
  if (!node) {
    element("p", t("Select a node to inspect its dependencies."), details);
    return;
  }
  element("h2", describe(node), details);
  element("p", [node.kind, node.type, node.template && t("template context")].filter(Boolean).join(" · "), details);
  if (entryProcesses.get(node.id)?.size)
    element("p", t("Entry point · {0}", [...entryProcesses.get(node.id)].join(", ")), details);
  if (node.opaque) element("p", t("⚠ Execution can continue outside the analyzed graph."), details);
  if (node.depth !== null && node.callFrames) element("p", node.depthComplete ? t("Depth {0} frames", node.depth) : t("Known depth {0} frames", node.depth), details);
  function button(label, callback) {
    const control = element("button", label, details);
    control.addEventListener("click", callback);
    return control;
  }
  if(!["instance","storage"].includes(node.kind)) button(t("Show impact"),()=>{options.view="impact";options.focus=[node.id];options.focusNode=node.id;options.direction="both";options.search=options.highlight=options.edgeKind=options.nodeKind="";syncControls();save();schedule(true);});
  if (graph.sequenceBodies && ["event", "method", "function", "handler", "generated"].includes(node.kind))
    button(t("Show sequence"), () => {
      options.view = "sequence";
      options.sequenceStart = node.id;
      syncControls();
      save();
      schedule(true);
    });
  if (node.source) button(t("Go to source"), () => navigate(node.id)).disabled = stale;
  if (node.kind === "instance" && options.view === "instances") {
    const hidden = visible?.hidden.get(node.id)?.length || 0;
    const closed = visible?.closed?.(node.id);
    button(closed ? (hidden ? t("Expand group ({0} hidden links)", hidden) : t("Expand group")) : t("Collapse group"), () => {
      options.expanded[node.id] = closed;
      save();
      schedule(true);
    });
  }
  if (node.kind !== "instance" || options.view === "instances") {
    for (const direction of ["incoming", "outgoing"]) button(direction === "incoming" ? t("Show incoming") : t("Show outgoing"), () => {
      options.direction = direction;
      if(options.view === "execution") options.view = "impact";
      options.focusNode = node.id;
      options.focus = [node.id];
      options.scope = options.search = options.highlight = options.nodeKind = options.edgeKind = "";
      syncControls();
      save();
      schedule(true);
    });
  }
  const sources = graph.edges.filter(edge => edge.source && (edge.from === node.id || edge.to === node.id));
  if (sources.length) {
    element("h3", t("Source locations"), details);
    const list = element("ul", "", details);
    for (const edge of sources) {
      const other = nodeIndex.get(edge.from === node.id ? edge.to : edge.from);
      const item = element("li", "", list);
      const label = `${edge.from === node.id ? "→" : "←"} ${edge.kind} · ${describe(other)} · ${t("line {0}", edge.source.start.line + 1)}`;
      const link = element("button", label, item);
      link.disabled = stale;
      link.addEventListener("click", () => navigate(edge.id, true));
    }
  }
}

function save() {
  vscode.setState({ project, options });
}

window.addEventListener("message", ({ data: message }) => {
  if (message.type !== "graph") return;
  const changedProject = project !== message.project;
  if (changedProject) {
    project = message.project;
    const previous = vscode.getState();
    options = previous?.project === project ? { ...defaults(), ...previous.options } : defaults();
    camera = undefined;
  }
  const changedGraph = message.data?.revision !== graph?.revision;
  graph = message.data;
  stale = message.stale;
  if (changedProject || changedGraph) {
    nodeIndex = new Map<any, any>((graph?.nodes || []).map(node => [node.id, node]));
    setChoices();
  }
  if (message.selection?.cycleId) {
    options = { ...defaults(), engine: options.engine, view: "cycles", highlight: message.selection.cycleId };
  } else if (message.selection?.nodes?.length) {
    options = { ...defaults(), engine: options.engine, view: "calls", focus: message.selection.nodes, selected: message.selection.nodes[0] };
  }
  selected = options.selected;
  syncControls();
  $("status").textContent = [message.running && t("Analyzing…"), stale && graph && t("Stale graph"),
    graph ? t("Analysis {0} · Revision {1}", analysisStatus(graph.analysis.status), graph.revision.slice(0, 12)) : t("Graph unavailable"),
    graph?.analysis.generatedEntriesAvailable === false && t("Generated entry points unavailable"),
    message.problem].filter(Boolean).join(" · ");
  $("refresh").disabled = message.running;
  save();
  schedule(changedProject || Boolean(message.selection?.cycleId || message.selection?.nodes?.length));
});

for (const id of controls) $(id).addEventListener(id === "search" ? "input" : "change", () => {
  if (id === "levels") options.levels = Math.max(0, Math.min(30, Math.floor(Number($(id).value) || 0)));
  else options[id] = $(id).value;
  if (id === "scope") options.focus = [];
  if (id === "focusNode") options.focus = options.focusNode ? [options.focusNode] : [];
  if (id === "view") { options.focus = []; options.focusNode = ""; options.highlight = options.search = options.edgeKind = options.nodeKind = ""; if(options.view==="impact" && nodeIndex.has(selected)) {options.focus=[selected];options.focusNode=selected;} }
  if(id==="highlight" && options.view==="execution" && options.highlight.startsWith("depth:")){options.entry=options.highlight.slice(6);}

  if (id === "highlight" && options.highlight && !(options.view === "execution" && options.highlight.startsWith("depth:"))) {
    options.view = options.highlight.startsWith("cycle:") ? "cycles" : "calls";
    options.scope = "";
  }
  syncControls();
  save();
  schedule(true);
});
$("structureOnly").addEventListener("change", () => { options.structuralOnly = $("structureOnly").checked; save(); schedule(true); });
$("hideEmptyBranches").addEventListener("change", () => { options.hideEmptyBranches = $("hideEmptyBranches").checked; save(); schedule(true); });
$("fit").addEventListener("click", fit);
$("reset").addEventListener("click", () => { options = defaults(); selected = undefined; syncControls(); save(); schedule(true); });
$("zoomIn").addEventListener("click", () => zoom(0.8));
$("zoomOut").addEventListener("click", () => zoom(1.25));
$("refresh").addEventListener("click", () => vscode.postMessage({ type: "refresh" }));
$("export").addEventListener("click", () => {
  if (graph && visible && !fitPending && !$("export").disabled) vscode.postMessage({ type: "export", view: options.view, revision: graph.revision,
    nodes: visible.nodes.flatMap(node => node.memberIds || [node.id]), edges: visible.edges.flatMap(edge => edge.ids),
    sequenceStart: visible.sequence ? visible.root.id : undefined, sequenceLevels: visible.sequence ? options.levels : undefined });
});
svg.addEventListener("wheel", event => {
  event.preventDefault();
  const { left, top, width, height } = svg.getBoundingClientRect();
  zoom(event.deltaY < 0 ? 0.86 : 1.16, (event.clientX - left) / width, (event.clientY - top) / height);
}, { passive: false });
svg.addEventListener("pointerdown", event => {
  if (event.button !== 0 || !camera) return;
  suppressClick = false;
  drag = { id: event.pointerId, x: event.clientX, y: event.clientY };
});
svg.addEventListener("pointermove", event => {
  if (!drag || drag.id !== event.pointerId) return;
  const dx = event.clientX - drag.x, dy = event.clientY - drag.y;
  if (!suppressClick && Math.abs(dx) + Math.abs(dy) < 5) return;
  suppressClick = true;
  svg.setPointerCapture(event.pointerId);
  camera.x -= dx * camera.width / svg.clientWidth;
  camera.y -= dy * camera.height / svg.clientHeight;
  drag.x = event.clientX;
  drag.y = event.clientY;
  applyCamera();
});
window.addEventListener("pointerup", () => { drag = undefined; });
svg.addEventListener("pointercancel", () => { drag = undefined; });
vscode.postMessage({ type: "ready" });
$("inspector").addEventListener("click", () => {
  const hidden = document.querySelector("main").classList.toggle("inspector-hidden");
  $("inspector").setAttribute("aria-pressed", String(!hidden));
  requestAnimationFrame(fit);
});
