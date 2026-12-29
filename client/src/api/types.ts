// DTO сервера (Gateway /api/v1, M6.0+) — контракты REST.
export interface BlockDescriptor {
  typeId: string;
  version: string;
  category?: string | null;
  displayName?: string | null;
  schema: {
    type?: string;
    properties?: Record<string, BlockPropertySchema>;
    required?: string[];
    [k: string]: unknown;
  };
}

export interface BlockPropertySchema {
  type?: string;
  title?: string;
  description?: string;
  default?: unknown;
  enum?: string[];
  enumTitles?: Record<string, string>;
  items?: unknown;
  format?: string;
  [k: string]: unknown;
}

export interface WorkflowListItem {
  id: string;
  name: string;
  version: string;
  updatedAt?: string;
}

export interface WorkflowDsl {
  schemaVersion: string;
  metadata: { id: string; name: string; description?: string; version: string };
  params?: unknown;
  vars?: unknown;
  settings?: unknown;
  environments?: Record<string, unknown>;
  // B11 (аудит 2026-12-29): секция правил событий §2 — переносится редактором без потерь
  eventHandlers?: unknown;
  graph: {
    nodes: DslNode[];
    edges: DslEdge[];
    groups?: unknown;
  };
  layout?: { visualGroups?: VisualGroup[] };
}

export interface DslNode {
  id: string;
  type: string;
  version?: string;
  title?: string;
  x?: number;
  y?: number;
  config?: Record<string, unknown>;
  itemMode?: string;
  onError?: string;
  activation?: string;
  missingBranchPolicy?: string;
  executeOnce?: boolean;
  checkpoint?: boolean;
  idempotencyKey?: string;
  group?: string;
  notes?: string;
  /** B11: node-политики (timeout/retry/circuit-breaker) — переносятся редактором без потерь */
  policies?: unknown;
}

export interface DslEdge {
  from: string;
  to: string;
  type?: string;
  condition?: string;
  expr?: string;
}

export interface VisualGroup {
  id: string;
  title: string;
  color?: string;
  collapsed?: boolean;
  children: string[];
}

export interface RunSummary {
  runId: string;
  workflowId: string;
  workflowName: string;
  status: string;
  startedAt: string;
  finishedAt?: string | null;
  error?: string | null;
  nodesTotal: number;
  nodesSucceeded: number;
  nodesFailed: number;
}

export interface RunsPage {
  total: number;
  page: number;
  pageSize: number;
  items: RunSummary[];
}

export interface NodeResponse {
  nodeId: string;
  status: string;
  attempt: number;
  error?: string | null;
  ports: Record<string, number>;
}

export interface EventResponse {
  at: string;
  type: string;
  nodeId?: string | null;
  message: string;
}

export interface RunResponse {
  runId: string;
  workflowId: string;
  status: string;
  error?: string | null;
  nodes: NodeResponse[];
  events: EventResponse[];
}

export interface CredentialDescriptor {
  id: string;
  kind: string;
  updatedAt?: string;
}

export interface WebhookRouteDto {
  route: string;
  workflowId: string;
  nodeId: string;
  method: string;
  responseMode: string;
}

export interface ExpressionEvaluateResult {
  result?: unknown;
}

export interface RunEventSignalr {
  runId: string;
  type: string;
  nodeId?: string | null;
  message: string;
  at: string;
}
