/**
 * Transport-neutral contracts mirroring the Meridian workflow and form
 * documents. The engine owns `execution`; the designer owns `canvas`.
 */

export interface WorkflowDefinitionDocument {
  definitionKey: string;
  version: number;
  execution: WorkflowExecutionGraph;
  canvas: WorkflowCanvas;
}

export interface WorkflowExecutionGraph {
  entryNodeId: string;
  nodes: Record<string, WorkflowNode>;
  edges: WorkflowEdge[];
}

export interface WorkflowNode {
  type: "human.form" | "activity" | "transform" | (string & {});
  formKey?: string;
  formVersion?: number;
  assigneeRoles?: string[];
  activityKey?: string;
  inputMap?: Record<string, string>;
  retry?: RetryPolicy;
  outputMap?: Record<string, string>;
}

export interface RetryPolicy {
  maxAttempts: number;
  backoffSeconds?: number;
}

export interface WorkflowEdge {
  from: string;
  to: string;
  when?: string;
}

export interface WorkflowCanvas {
  viewport?: CanvasViewport;
  nodes?: Record<string, CanvasNode>;
  [key: string]: unknown;
}

export interface CanvasViewport {
  x: number;
  y: number;
  zoom: number;
}

export interface CanvasNode {
  position: CanvasPosition;
  [key: string]: unknown;
}

export interface CanvasPosition {
  x: number;
  y: number;
}

/** Draft 2020-12 JSON Schema plus Meridian x-* role extensions. */
export type JsonSchema = Record<string, unknown>;

/** Opaque designer metadata; the form engine never interprets it. */
export type UiSchema = Record<string, unknown>;

export interface DualSchemaFormDefinition {
  formKey: string;
  version: number;
  jsonSchema: JsonSchema;
  uiSchema: UiSchema;
}

export interface ActivityDescriptor {
  key: string;
  displayName: string;
  category: string;
  inputSchema: JsonSchema;
  outputSchema: JsonSchema;
}

/**
 * Minimal structural subset of @xyflow/react's Node type. Keeping this local
 * means the adapter typechecks even when the optional peer dependency is not
 * installed.
 */
export interface ReactFlowNode<TData extends Record<string, unknown> = Record<string, unknown>> {
  id: string;
  type?: string;
  position: CanvasPosition;
  data: TData;
  [key: string]: unknown;
}

/** Minimal structural subset of @xyflow/react's Edge type. */
export interface ReactFlowEdge<TData extends Record<string, unknown> = Record<string, unknown>> {
  id: string;
  source: string;
  target: string;
  type?: string;
  label?: string;
  data?: TData;
  [key: string]: unknown;
}

export interface WorkflowReactFlowNodeData extends Record<string, unknown> {
  execution: WorkflowNode;
  label?: string;
}

export interface WorkflowReactFlowEdgeData extends Record<string, unknown> {
  when?: string;
}