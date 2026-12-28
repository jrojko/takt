import { layoutDependencyView } from "./layout";

/* ELK adapter. The renderer consumes the same geometry contract as the built-in layout. */
export function buildElkGraph(view, instanceView) {
  const base = layoutDependencyView(view, instanceView);
  const root: any = {id:'elk:root', children:[], edges:[], layoutOptions:{
    'elk.algorithm':'layered', 'elk.direction':instanceView?'RIGHT':'DOWN',
    'elk.edgeRouting':'ORTHOGONAL', 'elk.hierarchyHandling':'INCLUDE_CHILDREN',
    'elk.spacing.nodeNode':'40', 'elk.layered.spacing.nodeNodeBetweenLayers':'100',
    'elk.padding':'[top=36,left=36,bottom=36,right=36]'}};
  const nodes = new Map<any, any>(), portIds = new Map<any, any>(), edgeMap = new Map<any, any>();
  for (const n of view.nodes) {
    const p=base.positions.get(n.id), refs=base.ports.get(n.id)||[];
    const item: any={id:n.id,width:p.width,height:p.height};
    if(p.group) { item.children=[]; item.edges=[]; item.layoutOptions={'elk.padding':`[top=${p.head},left=20,bottom=20,right=20]`}; }
    if(refs.length) {
      item.layoutOptions={...item.layoutOptions,'elk.portConstraints':'FIXED_POS'};
      item.ports=refs.map((e,i)=>{const id=`elk:port:${n.id}:${i}`;portIds.set(e,id);return {id,width:8,height:8,x:p.width-4,y:49+i*23,layoutOptions:{'elk.port.side':'EAST'}};});
      // Fixed-position ports on resizable compound nodes are handled separately.
      if(p.group) item.layoutOptions['elk.portConstraints']='FIXED_ORDER';
    }
    nodes.set(n.id,item);
  }
  for(const [id,n] of nodes) (nodes.get(base.parent.get(id))||root).children.push(n);
  function ancestors(id) {const result=[];for(let p=base.parent.get(id);p;p=base.parent.get(p))result.push(p);return result;}
  base.routes.forEach(({edge:e},i)=>{
    const id=`elk:edge:${i}`, common=ancestors(e.from).find(a=>ancestors(e.to).includes(a));
    const owner=nodes.get(common)||root;
    owner.edges.push({id,sources:[portIds.get(e)||e.from],targets:[e.to]});edgeMap.set(id,e);
  });
  return {root,base,edgeMap,portIds};
}
export async function layoutWithElk(view,instanceView,elk) {
  const {root,base,edgeMap,portIds}=buildElkGraph(view,instanceView);
  const result=await elk.layout(root);
  const positions=new Map<any, any>(), portPositions=new Map<any, any>(), routes=[];
  function walk(node,ox,oy,isRoot=false) {
    const x=ox+(node.x||0),y=oy+(node.y||0);
    if(!isRoot) positions.set(node.id,{...base.positions.get(node.id),x,y,width:node.width,height:node.height});
    for(const p of node.ports||[]) portPositions.set(p.id,{x:x+p.x+p.width/2,y:y+p.y+p.height/2});
    for(const child of node.children||[]) walk(child,x,y);
    for(const e of node.edges||[]) {
      const edge=edgeMap.get(e.id); if(!edge) continue;
      const sections=e.sections||[]; if(!sections.length) throw Error(`ELK returned no route for ${e.id}`);
      const paths=sections.map(s=>[s.startPoint,...(s.bendPoints||[]),s.endPoint].map(p=>({x:p.x+x,y:p.y+y})));
      const points=paths[0], k=Math.floor((points.length-1)/2), a=points[k],b=points[k+1];
      routes.push({edge,port:portIds.has(edge),x:(a.x+b.x)/2,y:(a.y+b.y)/2-5,
        d:paths.map(ps=>ps.map((p,i)=>`${i?'L':'M'} ${p.x} ${p.y}`).join(' ')).join(' ')});
    }
  }
  walk(result,0,0,true);
  if(positions.size!==view.nodes.length||routes.length!==edgeMap.size) throw Error('Incomplete ELK geometry');
  const portGeometry=new Map<any, any>();
  for(const [edge,id] of portIds) {
    const p=portPositions.get(id),n=positions.get(edge.from);if(!p)throw Error('Missing ELK port');
    portGeometry.set(edge,{x:p.x-n.x,y:p.y-n.y});
  }
  return {...base,positions,routes,portGeometry,bounds:{width:result.width+36,height:result.height+36}};
}
