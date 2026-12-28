import * as path from "node:path";
import { pathKey } from "../core/paths";

export interface Point { line: number; character: number; }
export interface Source { file: string; start: Point; end: Point; }
export interface GraphNode {
  id: string; name: string; kind: string; source?: Source | null; declarationId?: string; instanceId?: string; instancePath?: string;
  depth?: number | null; depthComplete?: boolean;
}
export interface GraphEdge { id: string; from: string; to: string; kind: string; synchronous?: boolean; siteId?: string; source?: Source | null; }
export interface GraphMessage { code: string; severity: "error" | "warning" | "info"; message: string; source?: Source | null; edgeIds: string[]; cycleId?: string; }
export interface SequenceStep { kind: string; label: string; source?: Source; condition?: string; siteId?: string; edgeIds?: string[] | null; steps?: SequenceStep[] | null; }
/** Version 1 of the file that the compiler writes with --dependency-graph. */
export interface GraphData {
  schemaVersion: number; projectId: string; revision: string; analysis: { status: string };
  nodes: GraphNode[]; edges: GraphEdge[]; files: Array<{ file: string; sha256: string }>; configurationFiles?: string[];
  entryPoints: Array<{ nodeId: string }>; cycles: Array<{ id: string; nodeIds: string[]; edgeIds: string[] }>;
  depthResults: Array<{ nodeId: string; edgeIds: string[] }>; diagnostics: GraphMessage[];
  sequenceBodies?: Array<{ ownerId: string; steps: SequenceStep[] }>;
}
export interface Graph {
  data: GraphData; nodes: Map<string, GraphNode>; edges: Map<string, GraphEdge>; declarations: Map<string, Map<string, GraphNode[]>>;
  incoming: Map<string, GraphEdge[]>; outgoing: Map<string, GraphEdge[]>; executableSites: Map<string, GraphEdge[]>;
}

function validSource(source: Source | null | undefined): boolean {
  return source == null || (typeof source.file === "string" && path.isAbsolute(source.file) &&
    [source.start, source.end].every(point => point && Number.isInteger(point.line) && point.line >= 0 &&
      Number.isInteger(point.character) && point.character >= 0));
}

/** Reads the file of `--dependency-graph` and builds the indexes for navigation. Throws when it is not a graph of `project`. */
export function readGraph(text: string, project: string): Graph {
  const data = JSON.parse(text) as GraphData;
  if (data?.schemaVersion !== 1) throw new Error("Unsupported dependency graph schema");
  if (typeof data.projectId !== "string" || pathKey(data.projectId) !== pathKey(project) ||
      typeof data.revision !== "string" || !["complete", "incomplete", "unavailable"].includes(data.analysis?.status)) {
    throw new Error("Invalid dependency graph");
  }
  for (const key of ["nodes", "edges", "files", "entryPoints", "cycles", "depthResults", "diagnostics"]) {
    if (!Array.isArray(data[key as keyof GraphData])) throw new Error("Invalid dependency graph");
  }
  const nodes = new Map<string, GraphNode>(data.nodes.map(node => [node.id, node]));
  const edges = new Map<string, GraphEdge>(data.edges.map(edge => [edge.id, edge]));
  if (nodes.size !== data.nodes.length || edges.size !== data.edges.length ||
      !data.files.every(file => typeof file.file === "string" && path.isAbsolute(file.file) && /^[\da-f]{64}$/i.test(file.sha256))) {
    throw new Error("Invalid dependency graph");
  }
  const validEdges = (ids: string[]) => Array.isArray(ids) && ids.every(id => edges.has(id));
  if (!data.entryPoints.every(entry => nodes.has(entry.nodeId)) ||
      !data.cycles.every(cycle => Array.isArray(cycle.nodeIds) && cycle.nodeIds.length > 0 &&
        cycle.nodeIds.every(id => nodes.has(id)) && validEdges(cycle.edgeIds)) ||
      !data.depthResults.every(depth => nodes.has(depth.nodeId) && validEdges(depth.edgeIds)) ||
      !data.diagnostics.every(message => validSource(message.source) && validEdges(message.edgeIds))) {
    throw new Error("Invalid dependency graph analysis");
  }
  if (data.sequenceBodies !== undefined) {
    const owners = new Set(data.nodes.flatMap(node => [node.id, node.declarationId]).filter(Boolean));
    function validSequence(steps: SequenceStep[]): boolean {
      return Array.isArray(steps) && steps.every(step => step && typeof step.kind === "string" &&
        typeof step.label === "string" && validSource(step.source) &&
        (step.condition == null || typeof step.condition === "string") &&
        (step.siteId == null || typeof step.siteId === "string") && (step.edgeIds == null || validEdges(step.edgeIds)) &&
        (step.steps == null || validSequence(step.steps)));
    }
    if (!Array.isArray(data.sequenceBodies) || !data.sequenceBodies.every(body => body && owners.has(body.ownerId) &&
      validSequence(body.steps))) throw new Error("Invalid dependency sequence");
  }
  const incoming = new Map<string, GraphEdge[]>();
  const outgoing = new Map<string, GraphEdge[]>();
  const declarations = new Map<string, Map<string, GraphNode[]>>();
  const executableSites = new Map<string, GraphEdge[]>();
  for (const node of data.nodes) {
    if (typeof node.id !== "string" || typeof node.name !== "string" || !validSource(node.source))
      throw new Error("Invalid dependency node");
    if (!node.source || !node.declarationId || !["method", "function", "event", "handler"].includes(node.kind)) continue;
    const key = pathKey(node.source.file);
    if (!declarations.has(key)) declarations.set(key, new Map());
    const groups = declarations.get(key)!;
    if (!groups.has(node.declarationId)) groups.set(node.declarationId, []);
    groups.get(node.declarationId)!.push(node);
  }
  for (const edge of data.edges) {
    if (typeof edge.id !== "string" || !nodes.has(edge.from) || !nodes.has(edge.to) || !validSource(edge.source))
      throw new Error("Invalid dependency edge");
    if (!outgoing.has(edge.from)) outgoing.set(edge.from, []);
    if (!incoming.has(edge.to)) incoming.set(edge.to, []);
    outgoing.get(edge.from)!.push(edge);
    incoming.get(edge.to)!.push(edge);
    if (edge.synchronous && edge.source) {
      const key = pathKey(edge.source.file);
      if (!executableSites.has(key)) executableSites.set(key, []);
      executableSites.get(key)!.push(edge);
    }
  }
  return { data, nodes, edges, declarations, incoming, outgoing, executableSites };
}

/** One edge for every place in the source. */
export function sites(edges: readonly GraphEdge[]): GraphEdge[] {
  const bySite = new Map<string, GraphEdge>();
  for (const edge of edges)
    if (edge.source && !bySite.has(edge.siteId || edge.id)) bySite.set(edge.siteId || edge.id, edge);
  return [...bySite.values()];
}
