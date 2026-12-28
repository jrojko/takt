import { t } from "./l10n";

/** Unfold compiler-ordered bodies for presentation. No order or targets are inferred from adjacency. */
export function projectSequence(graph, rootId, levels, { hideEmptyBranches = false, expandedTargets = [], callOverrides = {} }: any = {}) {
  const nodes = new Map<any, any>(graph.nodes.map(node => [node.id, node]));
  const root = nodes.get(rootId);
  const bodies = new Map<any, any>((graph.sequenceBodies || []).map(body => [body.ownerId, body.steps]));
  const edges = new Map<any, any>(graph.edges.map(edge => [edge.id, edge]));
  const byCaller = new Map<any, any>();
  for (const edge of graph.edges) {
    if (!edge.synchronous || !edge.siteId) continue;
    let sites = byCaller.get(edge.from);
    if (!sites) byCaller.set(edge.from, sites = new Map<any, any>());
    let targets = sites.get(edge.siteId);
    if (!targets) sites.set(edge.siteId, targets = []);
    targets.push(edge);
  }
  const lanes = new Map<any, any>();
  const shownNodes = new Map<any, any>();
  const shownEdges = new Map<any, any>();
  const active = new Set<any>();
  const path = [];
  const expanded = new Set(expandedTargets);
  const rows = [];
  let truncated = false;
  let nextFrame = 0;

  function participant(node) {
    shownNodes.set(node.id, node);
    const id = node.instanceId || node.id;
    if (!lanes.has(id)) lanes.set(id, { id, nodeId: node.id, name: node.instancePath || node.name, type: node.type, kind: node.kind });
    return id;
  }

  function row(value) {
    if (rows.length >= 500) { truncated = true; return false; }
    rows.push(value);
    return true;
  }

  function frame(kind, label, body) {
    const id = nextFrame++;
    if (!row({ kind: "open", id, frameKind: kind, label })) return;
    body();
    row({ kind: "close", id });
  }

  function interaction(edge, caller, depth, label) {
    const target = nodes.get(edge.to);
    if (!target) return;
    const from = participant(caller);
    const to = participant(target);
    const conditional = edge.possible || edge.conditional;
    const recursive = active.has(target.id);
    const steps = bodies.get(target.id) || bodies.get(target.declarationId);
    const id = JSON.stringify([rootId, ...path, edge.id]);
    const expandable = !target.opaque && !recursive && Boolean(steps?.length);
    const isExpanded = expandable && (callOverrides[id] ?? depth < levels);
    const expansion = expandable ? { id, expanded: isExpanded, target: target.name } : undefined;
    if (!row({ kind: "message", from, to, edgeId: edge.id, conditional, expansion,
      label: label && (edge.kind === "handler" || !edge.siteId)
        ? `${edge.kind} · ${target.name} · ${label}` : `${edge.kind} · ${label || target.name}` })) return;
    shownEdges.set(edge.id, { ids: [edge.id] });
    if (target.opaque) row({ kind: "note", label: t("Opaque target · internal execution is unknown") });
    else if (recursive) row({ kind: "note", label: t("Recursion · expansion stops here") });
    else if (isExpanded) {
      path.push(edge.id);
      body(target, depth + 1);
      path.pop();
    } else if (!steps && depth < levels) body(target, depth + 1);
    row({ kind: "returnMessage", from: to, to: from, label: t("return · if completed") });
  }

  function targetsFor(step, caller) {
    return step.edgeIds?.map(id => edges.get(id)).filter(Boolean) || byCaller.get(caller.id)?.get(step.siteId) || [];
  }

  function hasActivity(step, caller) {
    if (step.kind === "loop") return true;
    if (step.kind === "interaction" || step.kind === "unordered") return true;
    return !step.steps || step.steps.some(child => hasActivity(child, caller));
  }

  function dispatch(step, caller, depth, alternatives) {
    const id = JSON.stringify([caller.id, step.siteId ?? alternatives.map(edge => edge.id)]);
    const isExpanded = expanded.has(id);
    const label = `${step.label || t("Indirect call")} · ${alternatives.length === 1 ? t("1 possible target") : t("{0} possible targets", alternatives.length)}`;
    const caption = target => [target.instancePath, target.name].filter(Boolean).join(" · ");
    const recipients = alternatives.map(edge => nodes.get(edge.to)).filter(Boolean).map(caption);
    if (!row({ kind: "dispatch", id, label, expanded: isExpanded, recipients, lane: participant(caller) })) return;
    for (const edge of alternatives) {
      const target = nodes.get(edge.to);
      if (target) shownNodes.set(target.id, target);
      shownEdges.set(edge.id, { ids: [edge.id] });
    }
    if (!isExpanded) return;
    if (alternatives.length === 1) {
      const edge = alternatives[0];
      const target = nodes.get(edge.to);
      if (target) frame("phase", caption(target),
        () => interaction(edge, caller, depth, step.label));
      return;
    }
    frame("choice", t("Alternative targets (one per call)"), () => {
      for (const edge of alternatives) {
        if (truncated) break;
        const target = nodes.get(edge.to);
        if (target) frame("branch", caption(target),
          () => interaction(edge, caller, depth, step.label));
      }
    });
  }

  function stepsFor(steps, caller, depth) {
    for (const step of steps) {
      if (truncated) break;
      const alternatives = targetsFor(step, caller);
      if (step.kind === "interaction" && alternatives.length === 1 && alternatives[0].kind !== "indirectCall") {
        interaction(alternatives[0], caller, depth, step.label);
      } else if (step.kind === "interaction" && alternatives.length) {
        dispatch(step, caller, depth, alternatives);
      } else if (step.kind === "unordered" && alternatives.length) {
        frame("unordered", step.label, () => {
          for (const edge of alternatives) {
            if (truncated) break;
            const target = nodes.get(edge.to);
            if (target) frame("phase", target.name, () => interaction(edge, caller, depth, ""));
          }
        });
      } else if (step.steps) {
        if (hideEmptyBranches && ["branch", "case", "choice", "optional", "elseIf"].includes(step.kind) && !hasActivity(step, caller))
          continue;
        // Conditions are displayed as text. Only interaction steps produce execution messages.
        const caption = [step.label, step.condition].filter(Boolean).join(" · ");
        frame(step.kind, caption, () => stepsFor(step.steps, caller, depth));
      } else if (step.kind === "return") {
        row({ kind: "exit", lane: participant(caller), callable: caller.name, label: step.label });
      } else if (["break", "continue", "fallthrough"].includes(step.kind)) {
        row({ kind: "transfer", transfer: step.kind, lane: participant(caller), label: step.label });
      } else if (step.kind === "interaction") {
        row({ kind: "note", label: t("Unresolved interaction · {0}", step.label || step.siteId || "?") });
      } else {
        row({ kind: "note", label: step.label });
      }
    }
  }

  function body(node, depth) {
    const steps = bodies.get(node.id) || bodies.get(node.declarationId);
    if (!steps) { row({ kind: "note", label: t("No structured body is available") }); return; }
    active.add(node.id);
    stepsFor(steps, node, depth);
    active.delete(node.id);
  }

  if (root && graph.sequenceBodies) {
    participant(root);
    if (root.opaque) row({ kind: "note", label: t("Opaque entry point · internal execution is unknown") });
    else body(root, 0);
  }
  return { root, rows, lanes: [...lanes.values()], nodes: [...shownNodes.values()], edges: [...shownEdges.values()], truncated };
}
