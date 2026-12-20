import { useState, useCallback, useRef, useEffect } from 'react';
import type {
  NodeDto,
  ApplicationDto,
  FeatureDto,
  FeatureMatrixRow,
  FetchError,
  CellState,
  NodeStateDto,
} from './types';
import { ConcurrencyLimiter } from './concurrency';
import { authFetch, isNodeSignatureRejected, toApiError } from '../../auth';

/**
 * Why a node's data could not be loaded. `signatureRejected` means the node is reachable but did not
 * accept the Manager's request signature, which is a different problem from the node being down.
 */
export interface NodeProblem {
  message: string;
  signatureRejected: boolean;
}

interface UseFeatureMatrixResult {
  nodes: NodeDto[];
  rows: FeatureMatrixRow[];
  errors: FetchError[];
  unreachableNodes: Map<string, NodeProblem>; // nodeName -> why the node's data could not be loaded
  nodeStates: Map<string, NodeStateDto>; // nodeName -> state
  isLoadingNodes: boolean;
  isLoading: boolean;
  refresh: () => void;
  toggleFeatureState: (nodeId: number, nodeName: string, application: string, feature: string, currentValue: boolean) => Promise<void>;
  deleteNode: (nodeId: number) => Promise<void>;
}

function generateErrorId(): string {
  return `${Date.now()}-${Math.random().toString(36).slice(2, 9)}`;
}

// JSON keeps the parts apart whatever characters the names contain, so "A::B" + "C" and "A" + "B::C"
// stay different rows; a joined string would merge them. Application rows use a one-element array
// (makeApplicationRowKey), so they can't collide with feature rows either.
function makeRowKey(application: string, feature: string): string {
  return JSON.stringify([application, feature]);
}

export function makeApplicationRowKey(application: string): string {
  return JSON.stringify([application]);
}

/** How often the matrix reloads in the background while the page is visible. */
export const AUTO_REFRESH_INTERVAL_MS = 30_000;

/**
 * Where one loading pass writes what it fetches. A visible load (first load, "Refresh") writes straight
 * into the page state, so rows appear as they arrive. A background load collects everything first and
 * replaces the page state at once, so the table doesn't flicker or collapse every 30 seconds.
 */
interface LoadTarget {
  signal: AbortSignal;
  limiter: ConcurrencyLimiter;
  // nodeName -> applicationName -> featureName -> state
  cache: Map<string, Map<string, Map<string, boolean>>>;
  // applicationName -> every feature seen for it on any node so far
  appFeatures: Map<string, Set<string>>;
  // null: the list of nodes could not be loaded
  setNodes: (nodes: NodeDto[] | null) => void;
  setCell: (application: string, feature: string, nodeName: string, cell: CellState) => void;
  // null: the node responded
  setNodeProblem: (nodeName: string, problem: NodeProblem | null) => void;
  setNodeState: (nodeName: string, state: NodeStateDto) => void;
  addError: (endpoint: string, message: string) => void;
  trackRequest: (delta: 1 | -1) => void;
}

function createError(endpoint: string, message: string): FetchError {
  return { id: generateErrorId(), timestamp: new Date(), endpoint, message };
}

function compareRows(a: FeatureMatrixRow, b: FeatureMatrixRow): number {
  const appCmp = a.application.localeCompare(b.application);
  if (appCmp !== 0) return appCmp;
  return a.feature.localeCompare(b.feature);
}

export function useFeatureMatrix(): UseFeatureMatrixResult {
  const [nodes, setNodes] = useState<NodeDto[]>([]);
  const [rows, setRows] = useState<FeatureMatrixRow[]>([]);
  const [errors, setErrors] = useState<FetchError[]>([]);
  const [unreachableNodes, setUnreachableNodes] = useState<Map<string, NodeProblem>>(new Map());
  const [nodeStates, setNodeStates] = useState<Map<string, NodeStateDto>>(new Map());
  const [isLoadingNodes, setIsLoadingNodes] = useState(true);
  const [pendingRequests, setPendingRequests] = useState(0);

  const abortControllerRef = useRef<AbortController | null>(null);
  const limiterRef = useRef<ConcurrencyLimiter>(new ConcurrencyLimiter(6));
  // Background load in progress, if any.
  const backgroundLoadRef = useRef<AbortController | null>(null);
  const isVisibleLoadRunningRef = useRef(false);
  const lastLoadAtRef = useRef(0);
  // Flag switches in progress, and a counter bumped when one starts or ends: a background load that
  // overlapped a switch may have read the state from before it, so its result is dropped.
  const switchesInProgressRef = useRef(0);
  const switchActivityRef = useRef(0);

  // Cache: nodeName -> applicationName -> Map(featureName -> boolean)
  const cacheRef = useRef<Map<string, Map<string, Map<string, boolean>>>>(new Map());
  // All known features per application: applicationName -> Set(featureNames)
  const appFeaturesRef = useRef<Map<string, Set<string>>>(new Map());

  const addError = useCallback((endpoint: string, message: string) => {
    setErrors((prev) => [...prev, createError(endpoint, message)]);
  }, []);

  const updateRowCell = useCallback(
    (application: string, feature: string, nodeName: string, cellState: CellState) => {
      setRows((prevRows) => {
        const key = makeRowKey(application, feature);
        const existingIndex = prevRows.findIndex((r) => r.key === key);

        if (existingIndex >= 0) {
          const updated = [...prevRows];
          updated[existingIndex] = {
            ...updated[existingIndex],
            cells: {
              ...updated[existingIndex].cells,
              [nodeName]: cellState,
            },
          };
          return updated;
        } else {
          // Create new row
          const newRow: FeatureMatrixRow = {
            key,
            application,
            feature,
            cells: { [nodeName]: cellState },
          };
          return [...prevRows, newRow].sort(compareRows);
        }
      });
    },
    []
  );

  const updateFeatureCellsForNode = useCallback(
    (feature: string, nodeName: string, newValue: boolean) => {
      setRows((prevRows) =>
        prevRows.map((row) => {
          if (row.feature !== feature) {
            return row;
          }

          const cell = row.cells[nodeName];
          if (cell?.kind !== 'value' && cell?.kind !== 'loading') {
            return row;
          }

          return {
            ...row,
            cells: {
              ...row.cells,
              [nodeName]: cell.kind === 'value'
                ? { ...cell, value: newValue }
                : { kind: 'value', value: newValue },
            },
          };
        })
      );
    },
    []
  );

  const fetchFeatures = useCallback(
    async (target: LoadTarget, nodeId: number, nodeName: string, applicationName: string) => {
      const endpoint = `/api/nodes/${nodeId}/applications/${encodeURIComponent(applicationName)}/features`;

      try {
        target.trackRequest(1);
        const timeoutSignal = AbortSignal.timeout(10000); // 10 second timeout
        const combinedSignal = AbortSignal.any([target.signal, timeoutSignal]);
        const response = await authFetch(endpoint, { signal: combinedSignal });

        if (!response.ok) {
          throw await toApiError(response);
        }

        const features: FeatureDto[] = await response.json();

        // Update cache
        if (!target.cache.has(nodeName)) {
          target.cache.set(nodeName, new Map());
        }
        const nodeCache = target.cache.get(nodeName)!;
        const appCache = new Map<string, boolean>();
        features.forEach((f) => appCache.set(f.name, f.state));
        nodeCache.set(applicationName, appCache);

        // Update known features for this application
        if (!target.appFeatures.has(applicationName)) {
          target.appFeatures.set(applicationName, new Set());
        }
        const knownFeatures = target.appFeatures.get(applicationName)!;
        features.forEach((f) => knownFeatures.add(f.name));

        // Update cells for features we received
        features.forEach((f) => {
          target.setCell(applicationName, f.name, nodeName, {
            kind: 'value',
            value: f.state,
            lastUsedAt: f.lastUsedAt,
            usesLast7Days: f.usesLast7Days,
            lastReadAt: f.lastReadAt,
            registeredAt: f.registeredAt,
            details: { description: f.description, links: f.links ?? [] },
          });
        });

        // For features known from other nodes but missing here, mark as unknown
        knownFeatures.forEach((featureName) => {
          if (!appCache.has(featureName)) {
            target.setCell(applicationName, featureName, nodeName, {
              kind: 'unknown',
              reason: 'Feature not present on this node',
            });
          }
        });
      } catch (err) {
        if (target.signal.aborted) return;

        const message = err instanceof Error ? err.message : 'Unknown error';
        target.addError(endpoint, message);

        // Mark all known features for this app as unknown for this node
        const knownFeatures = target.appFeatures.get(applicationName);
        if (knownFeatures) {
          knownFeatures.forEach((featureName) => {
            target.setCell(applicationName, featureName, nodeName, {
              kind: 'unknown',
              reason: message,
            });
          });
        }
      } finally {
        target.trackRequest(-1);
      }
    },
    []
  );

  const fetchApplications = useCallback(
    async (target: LoadTarget, node: NodeDto) => {
      const endpoint = `/api/nodes/${node.id}/applications`;

      try {
        const timeoutSignal = AbortSignal.timeout(10000); // 10 second timeout
        const combinedSignal = AbortSignal.any([target.signal, timeoutSignal]);
        const response = await authFetch(endpoint, { signal: combinedSignal });

        if (!response.ok) {
          throw await toApiError(response);
        }

        const applications: ApplicationDto[] = await response.json();

        // Node responded successfully - mark as reachable
        target.setNodeProblem(node.name, null);

        // Queue feature fetches for each application
        await Promise.all(applications.map((app) =>
          target.limiter.run(() => fetchFeatures(target, node.id, node.name, app.name))));
      } catch (err) {
        if (target.signal.aborted) return;
        const message = err instanceof Error ? err.message : 'Unknown error';
        target.addError(endpoint, message);

        // Mark node as unreachable
        target.setNodeProblem(node.name, { message, signatureRejected: isNodeSignatureRejected(err) });
      }
    },
    [fetchFeatures]
  );

  const fetchNodeState = useCallback(
    async (target: LoadTarget, node: NodeDto) => {
      const endpoint = `/api/nodes/${node.id}/state`;
      try {
        const timeoutSignal = AbortSignal.timeout(10000);
        const combinedSignal = AbortSignal.any([target.signal, timeoutSignal]);
        const response = await authFetch(endpoint, { signal: combinedSignal });
        if (!response.ok) return;
        const state: NodeStateDto = await response.json();
        target.setNodeState(node.name, state);
      } catch {
        // state is best-effort; failure is silent (unreachable status already shown elsewhere)
      }
    },
    []
  );

  const fetchNodes = useCallback(
    async (target: LoadTarget) => {
      const endpoint = '/api/nodes';

      try {
        const timeoutSignal = AbortSignal.timeout(10000); // 10 second timeout
        const combinedSignal = AbortSignal.any([target.signal, timeoutSignal]);
        const response = await authFetch(endpoint, { signal: combinedSignal });

        if (!response.ok) {
          throw await toApiError(response);
        }

        const nodeList: NodeDto[] = await response.json();
        target.setNodes(nodeList);

        // Fetch applications and state for each node
        await Promise.all(nodeList.flatMap((node) => [
          fetchApplications(target, node),
          fetchNodeState(target, node),
        ]));
      } catch (err) {
        if (target.signal.aborted) return;
        const message = err instanceof Error ? err.message : 'Unknown error';
        target.addError(endpoint, message);
        target.setNodes(null);
      }
    },
    [fetchApplications, fetchNodeState]
  );

  const refresh = useCallback(() => {
    // Abort previous requests, including a background load
    if (abortControllerRef.current) {
      abortControllerRef.current.abort();
    }
    backgroundLoadRef.current?.abort();
    backgroundLoadRef.current = null;
    limiterRef.current.clear();
    limiterRef.current = new ConcurrencyLimiter(6);

    // Clear state
    cacheRef.current.clear();
    appFeaturesRef.current.clear();
    setNodes([]);
    setRows([]);
    setErrors([]);
    setUnreachableNodes(new Map());
    setNodeStates(new Map());
    setIsLoadingNodes(true);
    setPendingRequests(0);

    // Create new abort controller
    const controller = new AbortController();
    abortControllerRef.current = controller;
    isVisibleLoadRunningRef.current = true;

    const target: LoadTarget = {
      signal: controller.signal,
      limiter: limiterRef.current,
      cache: cacheRef.current,
      appFeatures: appFeaturesRef.current,
      setNodes: (nodeList) => {
        if (nodeList) setNodes(nodeList);
        setIsLoadingNodes(false);
      },
      setCell: updateRowCell,
      setNodeProblem: (nodeName, problem) => {
        setUnreachableNodes((prev) => {
          if (!problem && !prev.has(nodeName)) return prev;
          const next = new Map(prev);
          if (problem) next.set(nodeName, problem);
          else next.delete(nodeName);
          return next;
        });
      },
      setNodeState: (nodeName, state) => {
        setNodeStates((prev) => new Map(prev).set(nodeName, state));
      },
      addError,
      trackRequest: (delta) => setPendingRequests((n) => n + delta),
    };

    void fetchNodes(target).finally(() => {
      if (abortControllerRef.current !== controller) return;
      isVisibleLoadRunningRef.current = false;
      lastLoadAtRef.current = Date.now();
    });
  }, [addError, fetchNodes, updateRowCell]);

  // Reloads everything in the background and replaces the page state at once when done. Skipped while
  // another load runs; the result is dropped if a visible load, the page closing or a flag switch
  // happened meanwhile.
  const refreshInBackground = useCallback(async () => {
    if (isVisibleLoadRunningRef.current || backgroundLoadRef.current || switchesInProgressRef.current > 0) {
      return;
    }

    const controller = new AbortController();
    backgroundLoadRef.current = controller;
    const switchActivityAtStart = switchActivityRef.current;

    let loadedNodes: NodeDto[] | null = null;
    const loadedRows = new Map<string, FeatureMatrixRow>();
    const loadedProblems = new Map<string, NodeProblem>();
    const loadedStates = new Map<string, NodeStateDto>();
    const loadedErrors: FetchError[] = [];
    const target: LoadTarget = {
      signal: controller.signal,
      limiter: new ConcurrencyLimiter(6),
      cache: new Map(),
      appFeatures: new Map(),
      setNodes: (nodeList) => { loadedNodes = nodeList; },
      setCell: (application, feature, nodeName, cell) => {
        const key = makeRowKey(application, feature);
        const row = loadedRows.get(key) ?? { key, application, feature, cells: {} };
        loadedRows.set(key, { ...row, cells: { ...row.cells, [nodeName]: cell } });
      },
      setNodeProblem: (nodeName, problem) => {
        if (problem) loadedProblems.set(nodeName, problem);
        else loadedProblems.delete(nodeName);
      },
      setNodeState: (nodeName, state) => { loadedStates.set(nodeName, state); },
      addError: (endpoint, message) => { loadedErrors.push(createError(endpoint, message)); },
      trackRequest: () => {},
    };

    try {
      await fetchNodes(target);
    } finally {
      if (backgroundLoadRef.current === controller) backgroundLoadRef.current = null;
    }

    if (controller.signal.aborted
        || switchActivityRef.current !== switchActivityAtStart
        || switchesInProgressRef.current > 0) {
      return;
    }

    lastLoadAtRef.current = Date.now();
    setErrors(loadedErrors);
    // The list of nodes failed (e.g. the Manager restarts): keep showing the last data with the error.
    if (!loadedNodes) return;

    cacheRef.current = target.cache;
    appFeaturesRef.current = target.appFeatures;
    setNodes(loadedNodes);
    setUnreachableNodes(loadedProblems);
    setNodeStates(loadedStates);
    setRows([...loadedRows.values()].sort(compareRows));
  }, [fetchNodes]);

  const toggleFeatureState = useCallback(
    async (nodeId: number, nodeName: string, application: string, feature: string, currentValue: boolean) => {
      const newValue = !currentValue;
      const endpoint = `/api/nodes/${nodeId}/applications/${encodeURIComponent(application)}/features/${encodeURIComponent(feature)}`;

      switchesInProgressRef.current += 1;
      switchActivityRef.current += 1;

      // Set cell to loading
      updateRowCell(application, feature, nodeName, { kind: 'loading' });

      try {
        const response = await authFetch(endpoint, {
          method: 'PUT',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ state: newValue }),
          signal: AbortSignal.timeout(10000), // 10 second timeout
        });

        if (!response.ok) {
          throw await toApiError(response);
        }

        // Update cache for every application that has this shared feature on the node.
        const nodeCache = cacheRef.current.get(nodeName);
        if (nodeCache) {
          nodeCache.forEach((appCache) => {
            if (!appCache.has(feature)) {
              return;
            }
            appCache.set(feature, newValue);
          });
        }

        updateFeatureCellsForNode(feature, nodeName, newValue);
      } catch (err) {
        const message = err instanceof Error ? err.message : 'Unknown error';
        addError(endpoint, message);
        // Mark as unknown on error - we can't confirm the current state
        updateRowCell(application, feature, nodeName, { kind: 'unknown', reason: message });
      } finally {
        switchesInProgressRef.current -= 1;
        switchActivityRef.current += 1;
      }
    },
    [addError, updateFeatureCellsForNode, updateRowCell]
  );

  const deleteNode = useCallback(
    async (nodeId: number) => {
      const endpoint = `/api/nodes/${nodeId}`;
      try {
        const response = await authFetch(endpoint, {
          method: 'DELETE',
          signal: AbortSignal.timeout(10000),
        });
        if (!response.ok) {
          throw await toApiError(response);
        }
        refresh();
      } catch (err) {
        const message = err instanceof Error ? err.message : 'Unknown error';
        addError(endpoint, message);
      }
    },
    [addError, refresh]
  );

  // Initial fetch
  useEffect(() => {
    refresh();

    return () => {
      if (abortControllerRef.current) {
        abortControllerRef.current.abort();
      }
      backgroundLoadRef.current?.abort();
      limiterRef.current.clear();
    };
  }, [refresh]);

  // Keep the states current: other people switch flags too. Reload every 30 seconds while the page is
  // visible, and right away when the user comes back to a page whose data is older than that.
  useEffect(() => {
    const interval = window.setInterval(() => {
      if (document.visibilityState === 'visible') {
        void refreshInBackground();
      }
    }, AUTO_REFRESH_INTERVAL_MS);

    const onVisibilityChange = () => {
      if (document.visibilityState === 'visible'
          && Date.now() - lastLoadAtRef.current >= AUTO_REFRESH_INTERVAL_MS) {
        void refreshInBackground();
      }
    };
    document.addEventListener('visibilitychange', onVisibilityChange);

    return () => {
      window.clearInterval(interval);
      document.removeEventListener('visibilitychange', onVisibilityChange);
    };
  }, [refreshInBackground]);

  return {
    nodes,
    rows,
    errors,
    unreachableNodes,
    nodeStates,
    isLoadingNodes,
    isLoading: isLoadingNodes || pendingRequests > 0,
    refresh,
    toggleFeatureState,
    deleteNode,
  };
}
