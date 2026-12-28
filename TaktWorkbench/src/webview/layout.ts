/* Dependency-free, deterministic component layout. Coordinates are SVG units. */
export function layoutDependencyView(view, instanceView) {
  const nodes = new Map<any, any>(view.nodes.map(n => [n.id, n]));
  const parent = new Map<any, any>(), children = new Map<any, any>();
  const ports = new Map<any, any>(), positions = new Map<any, any>();
  const portBinding = edge => instanceView && (edge.kind === "reference" || edge.kind === "computedInput");
  for (const e of view.edges) {
    if (instanceView && e.kind === "contains" && nodes.get(e.from)?.kind === "instance" && e.from !== e.to) {
      parent.set(e.to, e.from);
    }
    if (portBinding(e)) {
      if (!ports.has(e.from)) ports.set(e.from, []);
      ports.get(e.from).push(e);
    }
  }
  // Do not turn malformed containment cycles into recursive layout calls.
  for (const id of parent.keys()) {
    const seen = new Set([id]);
    for (let p = parent.get(id); p; p = parent.get(p)) {
      if (seen.has(p)) { parent.delete(id); break; }
      seen.add(p);
    }
  }
  for (const id of nodes.keys()) {
    const p = parent.get(id) || null;
    if (!children.has(p)) children.set(p, []);
    children.get(p).push(id);
  }
  const portLabel = e => {
    const prefix = nodes.get(e.from)?.instancePath;
    return e.siteId && prefix && e.siteId.startsWith(prefix + ".") ? e.siteId.slice(prefix.length + 1) : e.siteId || "reference";
  };
  const shortName = n => n.kind === "instance" ? (n.instancePath || n.name).split(".").pop() : n.name;
  function measure(id) {
    const n = nodes.get(id), kids = children.get(id) || [];
    const p = ports.get(id) || [];
    const label = shortName(n), type = n.type || n.instancePath || n.kind;
    const width = Math.max(164, Math.min(320, Math.max(label.length * 8, type.length * 6.7, ...p.map(e => portLabel(e).length * 7)) + 30));
    if (kids.length) {
      const box = arrange(kids);
      const head = 58 + p.length * 23;
      return { width: Math.max(width, box.width + 40), height: box.height + head + 20, group: true, box, head };
    }
    return { width, height: n.kind === "storage" ? 42 : 55 + p.length * 23, group: false };
  }
  function arrange(ids) {
    const set = new Set(ids), rank = new Map<any, any>(ids.map(id => [id, 0])), sizes = new Map<any, any>(ids.map(id => [id, measure(id)]));
    function lift(id) { while (id && !set.has(id)) id = parent.get(id); return id; }
    const adjacency = new Map<any, any>(ids.map(id => [id, new Set<any>()])), indegree = new Map<any, any>(ids.map(id => [id, 0]));
    for (const e of view.edges) {
      if (instanceView && e.kind === "contains") continue;
      const a = lift(e.from), b = lift(e.to);
      if (a && b && a !== b && !adjacency.get(a).has(b)) { adjacency.get(a).add(b); indegree.set(b, indegree.get(b) + 1); }
    }
    const queue = ids.filter(id => indegree.get(id) === 0);
    for (let i = 0; i < queue.length; i++) {
      const a = queue[i];
      for (const b of adjacency.get(a)) {
        rank.set(b, Math.max(rank.get(b), rank.get(a) + 1));
        indegree.set(b, indegree.get(b) - 1);
        if (!indegree.get(b)) queue.push(b);
      }
    }
    // Cyclic regions have no topological order: use projection distances.
    for (const id of ids) if (indegree.get(id)) rank.set(id, view.levels.get(id) || 0);
    const columns = new Map<any, any>();
    for (const id of ids) { const r = rank.get(id); if (!columns.has(r)) columns.set(r, []); columns.get(r).push(id); }
    const ordered = [...columns].sort(([a],[b]) => a-b);
    const heights = ordered.map(([,col]) => col.reduce((h,id) => h + sizes.get(id).height + 30, -30));
    const height = Math.max(0, ...heights), items = new Map<any, any>();
    let x = 0;
    ordered.forEach(([,col],i) => {
      let y = (height-heights[i])/2;
      for (const id of col) { const size = sizes.get(id); items.set(id,{...size,x,y}); y += size.height+30; }
      x += Math.max(...col.map(id => sizes.get(id).width)) + 108;
    });
    return { items, width: Math.max(0,x-108), height };
  }
  const root = arrange(children.get(null) || []);
  function flatten(box, ox, oy) {
    for (const [id,p] of box.items) {
      const absolute = {...p,x:p.x+ox,y:p.y+oy};
      positions.set(id,absolute);
      if (p.group) flatten(p.box,absolute.x+20,absolute.y+p.head);
    }
  }
  flatten(root,36,36);
  const incoming = new Map<any, any>(), outgoing = new Map<any, any>();
  const links = view.edges.filter(e => !(instanceView && e.kind === "contains" && parent.get(e.to) === e.from));
  for (const e of links) {
    if (!incoming.has(e.to)) incoming.set(e.to,[]);
    if (!outgoing.has(e.from)) outgoing.set(e.from,[]);
    incoming.get(e.to).push(e); outgoing.get(e.from).push(e);
  }
  const fraction = (arr,e) => (arr.indexOf(e)+1)/(arr.length+1);
  const routes = links.map(e => {
    const a=positions.get(e.from), b=positions.get(e.to), p=ports.get(e.from)||[];
    const port = portBinding(e);
    const ax=a.x+a.width, ay=port ? a.y+53+p.indexOf(e)*23 : a.y+Math.min(a.height,55)*fraction(outgoing.get(e.from),e);
    const forward=b.x>=ax+20, bx=forward?b.x:b.x+b.width;
    const by=b.y+Math.min(b.height,55)*fraction(incoming.get(e.to),e);
    const lane=outgoing.get(e.from).indexOf(e);
    const mid=forward ? ax+(bx-ax)*fraction(outgoing.get(e.from),e) : Math.max(ax,bx)+24+lane*12;
    const d=e.from===e.to ? `M ${ax} ${ay} H ${ax+34} V ${a.y-15} H ${a.x+a.width/2} V ${a.y}` : `M ${ax} ${ay} H ${mid} V ${by} H ${bx}`;
    return {edge:e,d,x:mid,y:(ay+by)/2-5,port,ax,ay};
  });
  return {positions, routes, ports, parent, portLabel, shortName, bounds:{width:root.width+100+Math.max(0,...[...outgoing.values()].map(x=>x.length*12)),height:root.height+72}};
}
