import type {
  CanvasNode,
  ReactFlowEdge,
  ReactFlowNode,
  WorkflowDefinitionDocument,
  WorkflowEdge,
  WorkflowNode,
  WorkflowReactFlowEdgeData,
  WorkflowReactFlowNodeData,
} from "./contracts.js";

export interface ReactFlowGraph {
  nodes: ReactFlowNode<WorkflowReactFlowNodeData>[];
  edges: ReactFlowEdge<WorkflowReactFlowEdgeData>[];
}

/**
 * Projects the engine-owned execution graph into React Flow nodes/edges. Node
 * positions come from `canvas`; the execution config is embedded in
 * `data.execution` and is never mixed with canvas state.
 */
export function toReactFlow(
  definition: WorkflowDefinitionDocument,
): ReactFlowGraph {
  const canvasNodes = definition.canvas.nodes ?? {};

  const nodes = Object.entries(definition.execution.nodes).map(
    ([id, execution]) => ({
      id,
      type: reactFlowNodeType(execution),
      position: canvasNodes[id]?.position ?? { x: 0, y: 0 },
      data: {
        execution,
        label: id,
      },
    }),
  );

  const edges = definition.execution.edges.map((edge, index) => ({
    id: edgeId(edge, index),
    source: edge.from,
    target: edge.to,
    label: edge.when,
    data: edge.when === undefined ? {} : { when: edge.when },
  }));

  return { nodes, edges };
}

/**
 * Rebuilds a workflow document from React Flow state. `execution` is restored
 * from node data, while node positions are written back only to `canvas`.
 */
export function fromReactFlow(
  nodes: ReactFlowNode<WorkflowReactFlowNodeData>[],
  edges: ReactFlowEdge<WorkflowReactFlowEdgeData>[],
  baseDefinition: WorkflowDefinitionDocument,
): WorkflowDefinitionDocument {
  const executionNodes: Record<string, WorkflowNode> = {};

  for (const node of nodes) {
    const execution = node.data?.execution ??
      baseDefinition.execution.nodes[node.id];
    if (!execution) {
      throw new Error(
        `React Flow node '${node.id}' has no Meridian execution config.`,
      );
    }

    executionNodes[node.id] = { ...execution };
  }

  const executionEdges: WorkflowEdge[] = edges.map((edge) => {
    const when = edge.data?.when ??
      (typeof edge.label === "string" ? edge.label : undefined);

    return when === undefined
      ? { from: edge.source, to: edge.target }
      : { from: edge.source, to: edge.target, when };
  });

  const canvasNodes: Record<string, CanvasNode> = {
    ...(baseDefinition.canvas.nodes ?? {}),
  };

  for (const node of nodes) {
    const existing = canvasNodes[node.id] ?? {
      position: { x: 0, y: 0 },
    };
    canvasNodes[node.id] = {
      ...existing,
      position: {
        x: node.position.x,
        y: node.position.y,
      },
    };
  }

  return {
    definitionKey: baseDefinition.definitionKey,
    version: baseDefinition.version,
    execution: {
      ...baseDefinition.execution,
      nodes: executionNodes,
      edges: executionEdges,
    },
    canvas: {
      ...baseDefinition.canvas,
      nodes: canvasNodes,
    },
  };
}

function reactFlowNodeType(node: WorkflowNode): string {
  switch (node.type) {
    case "human.form":
      return "humanForm";
    case "activity":
      return "activity";
    case "transform":
      return "transform";
    default:
      return "default";
  }
}

function edgeId(edge: WorkflowEdge, index: number): string {
  return `${edge.from}->${edge.to}:${index}`;
}