export function entryProcesses(entries) {
  const processes = new Map<any, any>();
  for (const { nodeId, process } of entries) {
    if (!processes.has(nodeId)) processes.set(nodeId, new Set<any>());
    if (process) processes.get(nodeId).add(process);
  }
  return processes;
}

// Aggregate only observed relationships; never use the quotient graph for recursion.
function typeView(graph, options) {
  const byId = new Map<any, any>(graph.nodes.map(n => [n.id,n]));
  const types = new Map<any, any>(), mapping = new Map<any, any>();
  for (const n of graph.nodes) {
    const type = n.type || byId.get(n.instanceId)?.type;
    if (!type) continue;
    const id = `view:type:${type}`;
    if (!types.has(id)) types.set(id,{id,kind:"type",name:type,type,memberIds:[],instanceIds:[],depth:null});
    const t=types.get(id); t.memberIds.push(n.id); mapping.set(n.id,id);
    if(n.kind==="instance" && !n.template) t.instanceIds.push(n.id);
  }
  const edges=new Map<any, any>();
  for(const e of graph.edges) {
    const from=mapping.get(e.from),to=mapping.get(e.to);
    if(!from||!to|| (from===to && e.kind==="contains" && byId.get(e.to).kind!=="instance")) continue;
    if(options.edgeKind && e.kind!==options.edgeKind) continue;
    const dashed=Boolean(e.conditional||e.possible),key=JSON.stringify([from,to,e.kind,dashed]);
    if(!edges.has(key)) edges.set(key,{from,to,kind:e.kind,dashed,ids:[],highlight:false});
    edges.get(key).ids.push(e.id);
  }
  const query=options.search.trim().toLowerCase();
  const seeds=options.focus.map(id=>mapping.get(id)||id).filter(id=>types.has(id));
  const scope=options.scope && mapping.get(options.scope);
  const levels=new Map<any, any>(), queue=[];
  function add(id,l){if(!levels.has(id)){levels.set(id,l);queue.push(id);}}
  const adj=new Map<any, any>();
  function link(a,b){if(!adj.has(a))adj.set(a,new Set<any>());adj.get(a).add(b);}
  for(const e of edges.values()){if(options.direction!=="incoming")link(e.from,e.to);if(options.direction!=="outgoing")link(e.to,e.from);}
  for(const id of scope?[scope]:seeds.length?seeds:types.keys()) if(!query||types.get(id).name.toLowerCase().includes(query))add(id,0);
  for(let i=0;i<queue.length;i++){const id=queue[i];if(!query&&levels.get(id)<options.levels)for(const next of adj.get(id)||[])add(next,levels.get(id)+1);}
  return {nodes:queue.map(id=>types.get(id)),edges:[...edges.values()].filter(e=>levels.has(e.from)&&levels.has(e.to)),hidden:new Map<any, any>(),levels};
}
export function projectView(graph, options) {
  if(options.view==="types") return typeView(graph,options);
  const trace=options.view==="execution"||options.view==="impact";
  if(trace) {
    const focus=options.view==="execution" ? (options.entry ? [options.entry] : graph.entryPoints.map(e=>e.nodeId)) : options.focus;
    if(!focus.length) return {nodes:[],edges:[],hidden:new Map<any, any>(),levels:new Map<any, any>()};
    // Incoming and outgoing traversals must be separate, not an undirected flood.
    const dirs=options.view==="execution"?["outgoing"]:options.direction==="both"?["incoming","outgoing"]:[options.direction];
    const byId=new Map<any, any>(graph.nodes.map(n=>[n.id,n]));
    const candidates=graph.edges.filter(e=>e.synchronous&&(!options.edgeKind||options.edgeKind===e.kind));
    const levels=new Map<any, any>(), traversed=new Set<any>();
    for(const dir of dirs){
      const adj=new Map<any, any>(),seen=new Map<any, any>(),queue=[];
      for(const e of candidates){const a=dir==="incoming"?e.to:e.from;if(!adj.has(a))adj.set(a,[]);adj.get(a).push(e);}
      function add(id,l){if(byId.has(id)&&!seen.has(id)){seen.set(id,l);queue.push(id);levels.set(id,Math.min(l,levels.get(id)??Infinity));}}
      for(const id of focus)add(id,0);
      for(let i=0;i<queue.length;i++){const id=queue[i],l=seen.get(id);if(l>=options.levels)continue;for(const e of adj.get(id)||[]){traversed.add(e.id);add(dir==="incoming"?e.from:e.to,l+1);}}
    }
    const query=options.search.trim().toLowerCase();
    const nodes=[...levels.keys()].map(id=>byId.get(id)).filter(n=>focus.includes(n.id)||((!options.nodeKind||n.kind===options.nodeKind)&&(!query||[n.name,n.type,n.instancePath].some(v=>v?.toLowerCase().includes(query)))));
    const ids=new Set(nodes.map(n=>n.id)), edges=new Map<any, any>();
    const marked=new Set(graph.depthResults.find(d=>`depth:${d.nodeId}`===options.highlight)?.edgeIds||[]);
    for(const e of candidates){if(!traversed.has(e.id)||!ids.has(e.from)||!ids.has(e.to))continue;const dashed=Boolean(e.conditional||e.possible),highlight=marked.has(e.id),key=JSON.stringify([e.from,e.to,e.kind,dashed,highlight]);if(!edges.has(key))edges.set(key,{from:e.from,to:e.to,kind:e.kind,dashed,highlight,ids:[]});edges.get(key).ids.push(e.id);}
    return {nodes,edges:[...edges.values()],levels,hidden:new Map<any, any>(),trace:{focus,reachable:levels.size,shown:nodes.length,opaque:[...levels.keys()].filter(id=>byId.get(id).opaque).length}};
  }
  const byId = new Map<any, any>(graph.nodes.map(node => [node.id, node]));
  const parents = new Map<any, any>();
  for (const edge of graph.edges) {
    if (edge.kind === "contains" && byId.get(edge.from).kind === "instance") parents.set(edge.to, edge.from);
  }

  const depthById = new Map<any, any>();
  function groupDepth(id) {
    if (!id) return -1;
    if (!depthById.has(id)) depthById.set(id, 1 + groupDepth(parents.get(id)));
    return depthById.get(id);
  }
  const groupsClosed = new Map<any, any>();
  function closed(id) {
    return options.expanded[id] === false || (options.expanded[id] !== true && groupDepth(id) > 0);
  }
  function representative(node) {
    let result = node.id;
    for (let parent = parents.get(result); parent; parent = parents.get(parent)) {
      if (closed(parent)) result = parent;
    }
    return result;
  }

  const cycle = graph.cycles.find(item => item.id === options.highlight);
  const depth = graph.depthResults.find(item => `depth:${item.nodeId}` === options.highlight);
  const highlight = new Set(cycle?.edgeIds || depth?.edgeIds || []);
  const roots = new Set(options.focus.filter(id => byId.has(id)));
  const instanceView = options.view === "instances";
  const cycleView = options.view === "cycles";
  const visibleCycle = cycleView ? cycle || graph.cycles[0] : undefined;
  if (visibleCycle) for (const id of visibleCycle.nodeIds) roots.add(id);
  if (cycleView && !visibleCycle) return { nodes: [], edges: [], hidden: groupsClosed, levels: new Map<any, any>() };
  const cycleNodes = visibleCycle && new Set(visibleCycle.nodeIds);
  const marked = visibleCycle ? new Set(visibleCycle.edgeIds) : highlight;

  function inScope(node) {
    if (!options.scope) return true;
    for (let id = node.id; id; id = parents.get(id)) if (id === options.scope) return true;
    return highlight.size > 0 && roots.has(node.id);
  }
  const portBinding = edge => edge.kind === "reference" || edge.kind === "computedInput";
  function allowed(edge) {
    if (highlight.has(edge.id)) return true;
    if (options.edgeKind && options.edgeKind !== edge.kind) return false;
    if (instanceView && options.structuralOnly && !options.edgeKind) {
      return portBinding(edge) || (edge.kind === "contains" &&
        byId.get(edge.from).kind === "instance" &&
        (byId.get(edge.to).kind === "instance" || options.expanded[edge.from] === true));
    }
    const taskOperation = ["taskEnable", "taskDisable"].includes(edge.kind);
    if (instanceView) return portBinding(edge) || edge.kind === "contains" && byId.get(edge.from).kind === "instance" || edge.synchronous || taskOperation;
    if (cycleNodes) return edge.synchronous && cycleNodes.has(edge.from) && cycleNodes.has(edge.to);
    if (!edge.synchronous && !(taskOperation && options.view !== "events")) return false;
    if (options.view === "events") return ["emit", "handler"].includes(edge.kind) || byId.get(edge.from).kind === "handler";
    return true;
  }
  const edges = new Map<any, any>();
  const adjacent = new Map<any, any>();
  function addNeighbor(id, neighbor) {
    if (!adjacent.has(id)) adjacent.set(id, new Set<any>());
    adjacent.get(id).add(neighbor);
  }
  for (const edge of graph.edges) {
    if (!allowed(edge)) continue;
    const source = byId.get(edge.from);
    const target = byId.get(edge.to);
    if (!inScope(source) || !inScope(target)) continue;
    let from = instanceView ? representative(source) : source.id;
    let to = instanceView ? representative(target) : target.id;
    if (instanceView && edge.kind !== "contains" && !highlight.has(edge.id)) {
      if (source.instanceId && closed(source.instanceId)) from = representative(byId.get(source.instanceId));
      if (target.instanceId && closed(target.instanceId)) to = representative(byId.get(target.instanceId));
    }
    if (instanceView && from === to && (source.id !== from || target.id !== to) && !highlight.has(edge.id)) {
      if (edge.kind === "contains") continue;
      if (!groupsClosed.has(from)) groupsClosed.set(from, []);
      groupsClosed.get(from).push(edge.id);
      continue;
    }
    if (options.direction !== "incoming") addNeighbor(from, to);
    if (options.direction !== "outgoing") addNeighbor(to, from);
    const highlightEdge = marked.has(edge.id);
    const key = JSON.stringify([from, to, edge.kind, edge.conditional || edge.possible, highlightEdge, portBinding(edge) ? edge.siteId : null]);
    if (!edges.has(key)) edges.set(key, { from, to, kind: edge.kind, dashed: edge.conditional || edge.possible, ids: [], siteId: edge.siteId, highlight: highlightEdge });
    const aggregate = edges.get(key);
    aggregate.ids.push(edge.id);
  }

  const matched = new Set<any>();
  const query = options.search.trim().toLowerCase();
  for (const node of graph.nodes) {
    if (!inScope(node) || options.nodeKind && node.kind !== options.nodeKind) continue;
    if (query && ![node.name, node.type, node.instancePath].some(value => value?.toLowerCase().includes(query))) continue;
    if (query || options.nodeKind) matched.add(node.id);
  }
  const filtered = query || options.nodeKind;
  const seeds = filtered ? [...matched] : roots.size ? [...roots] : instanceView
    ? graph.nodes.filter(node => node.kind === "instance" && !node.template && (!parents.has(node.id) || node.id === options.scope))
      .map(node => node.id)
    : graph.entryPoints.filter(entry => inScope(byId.get(entry.nodeId))).map(entry => entry.nodeId);
  if (instanceView && !seeds.length && !filtered)
    seeds.push(...graph.nodes.filter(node => node.kind === "instance" && inScope(node) && !parents.has(node.id)).map(node => node.id));
  const levels = new Map<any, any>();
  const queue = [];
  function enqueue(id, level) {
    if (!levels.has(id)) {
      levels.set(id, level);
      queue.push(id);
    }
  }
  for (const id of seeds) {
    const node = byId.get(id);
    if (node && inScope(node)) enqueue(instanceView && !query ? representative(node) : id, 0);
  }
  if (visibleCycle) for (const id of visibleCycle.nodeIds) if (byId.has(id)) enqueue(id, 0);
  for (const edge of edges.values()) if (edge.highlight) {
    enqueue(edge.from, 0);
    enqueue(edge.to, 0);
  }
  for (let i = 0; i < queue.length; i++) {
    const id = queue[i];
    const level = levels.get(id);
    if (level >= options.levels || filtered) continue;
    for (const neighbor of adjacent.get(id) || []) enqueue(neighbor, level + 1);
  }
  const nodes = queue.map(id => byId.get(id)).filter(node => node && (!options.nodeKind || node.kind === options.nodeKind));
  const ids = new Set(nodes.map(node => node.id));
  return { nodes, edges: [...edges.values()].filter(edge => ids.has(edge.from) && ids.has(edge.to)), hidden: groupsClosed, levels, parents, closed };
}
