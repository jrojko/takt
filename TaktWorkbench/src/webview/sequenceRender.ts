import { t } from "./l10n";

export function renderSequence(scene, diagram, draw, navigate, stale, toggleTargets: any = () => {}, toggleCall: any = () => {}) {
  const left = 130, laneWidth = 270, firstRow = 105;
  const positions = [];
  let cursor = firstRow;
  for (const row of diagram.rows) {
    positions.push(cursor);
    cursor += row.kind === "close" ? 13 : row.kind === "open" ? 27 : row.kind === "returnMessage" ? 28 : row.kind === "dispatch" ? 49 : 38;
  }
  const width = Math.max(550, 2 * left + laneWidth * Math.max(1, diagram.lanes.length - 1));
  const height = Math.max(190, cursor + 35);
  const x = new Map<any, any>(diagram.lanes.map((lane, index) => [lane.id, left + index * laneWidth]));
  const text = (parent, x, y, value, attributes = {}) => {
    const label = draw("text", { x, y, ...attributes }, parent);
    const singleLine = value.replace(/\r?\n[ \t]*/g, " ");
    const available = attributes["text-anchor"] === "middle" ? 2 * Math.min(x, width - x) : width - x;
    const limit = Math.max(8, Math.floor((available - 16) / 8));
    label.textContent = singleLine.length > limit ? singleLine.slice(0, limit - 1) + "…" : singleLine;
    if (label.textContent !== value) draw("title", {}, label).textContent = value;
  };
  const action = (group, label, handler) => {
    if (stale) return;
    group.setAttribute("role", "button");
    group.setAttribute("tabindex", 0);
    group.setAttribute("aria-label", label);
    group.addEventListener("dblclick", handler);
    group.addEventListener("keydown", event => {
      if (event.key === "Enter") { event.preventDefault(); handler(); }
    });
  };
  const toggle = (group, row, label, handler) => {
    group.setAttribute("role", "button");
    group.setAttribute("tabindex", 0);
    group.setAttribute("aria-label", label);
    group.setAttribute("aria-expanded", row.expanded);
    group.addEventListener("click", event => handler(row.id, event, row.expanded));
    group.addEventListener("keydown", event => {
      if (event.key === "Enter" || event.key === " ") {
        event.preventDefault();
        handler(row.id, event, row.expanded);
      }
    });
  };

  const frames = draw("g", {}, scene);
  const lines = draw("g", {}, scene);
  const activations = draw("g", {}, scene);
  const foreground = draw("g", {}, scene);
  const active = [];
  const activation = (lane, start, end, depth = 0) => {
    const center = x.get(lane);
    if (center == null) return;
    draw("rect", { x: center - 4 + depth * 5, y: start, width: 8, height: Math.max(8, end - start), rx: 2, class: "sequence-activation" }, activations);
  };
  if (diagram.lanes.length) activation(diagram.lanes[0].id, 76, cursor);
  const open = new Map<any, any>();
  diagram.rows.forEach((row, index) => {
    const y = positions[index];
    if (row.kind === "open") {
      const margin = 16 + open.size * 12;
      const box = draw("g", { class: "sequence-frame", "data-frame-kind": row.frameKind }, frames);
      const rect = draw("rect", { x: margin, y: y - 20, width: Math.max(50, width - 2 * margin), rx: 4 }, box);
      open.set(row.id, { y, rect });
      const tag = ({choice:"alt", branch:"branch", elseIf:"else if", loop:"loop", optional:"opt", unordered:"unordered", phase:"phase", case:"case"})[row.frameKind] || row.frameKind;
      const tabWidth = Math.max(40, tag.length * 7 + 16);
      draw("rect", { x: margin, y: y - 20, width: tabWidth, height: 23, rx: 3, class: "sequence-frame-tab", "data-frame-kind": row.frameKind }, foreground);
      text(foreground, margin + 8, y - 5, tag, { class: "sequence-tag" });
      text(foreground, margin + tabWidth + 9, y - 5, row.label, { class: "sequence-label" });
    } else if (row.kind === "close") {
      const frame = open.get(row.id);
      if (!frame) return;
      frame.rect.setAttribute("height", y - frame.y + 16);
      open.delete(row.id);
    } else if (row.kind === "note") {
      text(foreground, width / 2, y, row.label, { class: "sequence-note", "text-anchor": "middle" });
    } else if (row.kind === "exit") {
      const center = x.get(row.lane);
      const group = draw("g", { class: "sequence-exit" }, foreground);
      draw("rect", { x: center - 5, y: y - 11, width: 10, height: 10 }, group);
      text(group, center + 13, y, t("Exit {0} · {1}", row.callable, row.label));
    } else if (row.kind === "transfer") {
      const center = x.get(row.lane);
      const group = draw("g", { class: "sequence-exit", "data-transfer": row.transfer }, foreground);
      draw("path", { d: `M ${center - 5} ${y - 11} l 10 5 -10 5 z`, class: "sequence-transfer" }, group);
      text(group, center + 13, y, row.label);
    } else if (row.kind === "dispatch") {
      const group = draw("g", { class: "sequence-dispatch" }, foreground);
      draw("rect", { x: 20, y: y - 19, width: width - 40, height: 39, rx: 5 }, group);
      text(group, 30, y, `${row.expanded ? "▾" : "▸"} ${row.label}`);
      text(group, 30, y + 14, row.recipients.join("  ·  "), { class: "sequence-recipient" });
      const description = [row.label, ...row.recipients].join("\n");
      draw("title", {}, group).textContent = description;
      toggle(group, row, description, toggleTargets);
    } else {
      const from = x.get(row.from), to = x.get(row.to);
      const returning = row.kind === "returnMessage";
      if (returning) {
        const call = active.pop();
        if (call) activation(call.lane, call.y, y + 4, call.depth);
      } else {
        active.push({ lane: row.to, y: y + 4, depth: active.filter(item => item.lane === row.to).length + (row.to === diagram.lanes[0]?.id ? 1 : 0) });
      }
      const group = draw("g", { class: `sequence-message${returning || row.conditional ? " dashed" : ""}`, "data-message-kind": returning ? "return" : row.label.split(" · ")[0] }, foreground);
      const d = from === to ? `M ${from} ${y - 7} h 44 v 17 H ${to}` : `M ${from} ${y + 4} H ${to}`;
      draw("path", { d, "marker-end": "url(#arrow)" }, group);
      text(group, from === to ? from + 49 : (from + to) / 2, y - 9, row.label,
        { "text-anchor": from === to ? "start" : "middle" });
      if (row.edgeId) action(group, row.label, () => navigate(row.edgeId, true));
      if (row.expansion) {
        const expand = draw("g", { class: "sequence-dispatch sequence-call-toggle" }, foreground);
        const label = row.expansion.expanded ? t("Collapse {0}", row.expansion.target) : t("Expand {0}", row.expansion.target);
        draw("rect", { x: 18, y: y - 15, width: 20, height: 20, rx: 4 }, expand);
        text(expand, 28, y, row.expansion.expanded ? "−" : "+", { "text-anchor": "middle" });
        draw("title", {}, expand).textContent = label;
        toggle(expand, row.expansion, label, toggleCall);
      }
    }
  });
  for (const call of active) activation(call.lane, call.y, cursor, call.depth);
  for (const frame of open.values()) frame.rect.setAttribute("height", height - frame.y);

  for (const lane of diagram.lanes) {
    const center = x.get(lane.id);
    draw("line", { x1: center, x2: center, y1: 76, y2: height - 24, class: "sequence-lifeline" }, lines);
    const group = draw("g", { class: "node instance" }, foreground);
    draw("rect", { x: center - 112, y: 16, width: 224, height: 60, rx: 4, class: "node-body" }, group);
    const name = lane.name.length > 30 ? lane.name.slice(0, 29) + "…" : lane.name;
    text(group, center, 40, name, { "text-anchor": "middle", class: "node-name" });
    text(group, center, 59, lane.type || lane.kind || t("participant"), { "text-anchor": "middle", class: "sequence-recipient" });
    draw("title", {}, group).textContent = lane.name;
    action(group, lane.name, () => navigate(lane.nodeId));
  }
  return { width, height };
}
