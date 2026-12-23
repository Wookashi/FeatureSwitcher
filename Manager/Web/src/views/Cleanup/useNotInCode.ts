import { useCallback, useEffect, useRef, useState } from 'react';
import { authFetch, toApiError } from '../../auth';

interface NodeRef {
  id: number;
  name: string;
}

export interface NotInCodeFeature {
  nodeId: number;
  nodeName: string;
  applicationName: string;
  featureName: string;
  state: boolean;
  notInCodeSince: string;
  lastUsedAt: string;
  lastReadAt: string | null;
}

interface NodeResponse {
  supported: boolean;
  features: Omit<NotInCodeFeature, 'nodeId' | 'nodeName'>[];
}

export interface NodeProblem {
  nodeName: string;
  message: string;
}

/**
 * Features each node hides because their application registered without them (ADR 0011). Nodes older
 * than 1.4.0 do not report them and are listed separately.
 */
export function useNotInCode() {
  const [features, setFeatures] = useState<NotInCodeFeature[]>([]);
  const [unsupportedNodes, setUnsupportedNodes] = useState<string[]>([]);
  const [problems, setProblems] = useState<NodeProblem[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [isLoading, setIsLoading] = useState(false);
  const abortRef = useRef<AbortController | null>(null);

  const refresh = useCallback(async () => {
    abortRef.current?.abort();
    const controller = new AbortController();
    abortRef.current = controller;
    setIsLoading(true);
    setError(null);

    try {
      const nodesResp = await authFetch('/api/nodes', { signal: controller.signal });
      if (!nodesResp.ok) {
        throw new Error(`Failed to list nodes (HTTP ${nodesResp.status})`);
      }
      const nodes: NodeRef[] = await nodesResp.json();

      const results = await Promise.all(nodes.map(async (node) => {
        const resp = await authFetch(`/api/nodes/${node.id}/not-in-code/features`, { signal: controller.signal });
        if (!resp.ok) {
          return { node, problem: (await toApiError(resp)).message };
        }
        const body: NodeResponse = await resp.json();
        return { node, body };
      }));

      const all: NotInCodeFeature[] = [];
      const unsupported: string[] = [];
      const failed: NodeProblem[] = [];
      for (const result of results) {
        if ('problem' in result) {
          failed.push({ nodeName: result.node.name, message: result.problem ?? 'Unknown error' });
        } else if (!result.body.supported) {
          unsupported.push(result.node.name);
        } else {
          all.push(...result.body.features.map((f) => ({ ...f, nodeId: result.node.id, nodeName: result.node.name })));
        }
      }

      setFeatures(all);
      setUnsupportedNodes(unsupported);
      setProblems(failed);
    } catch (err) {
      if (err instanceof DOMException && err.name === 'AbortError') {
        return;
      }
      setError(err instanceof Error ? err.message : String(err));
    } finally {
      setIsLoading(false);
    }
  }, []);

  useEffect(() => {
    void refresh();
    return () => abortRef.current?.abort();
  }, [refresh]);

  return { features, unsupportedNodes, problems, error, isLoading, refresh };
}
