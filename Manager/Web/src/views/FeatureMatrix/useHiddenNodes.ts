import { useCallback, useEffect, useMemo, useState } from 'react';

const STORAGE_KEY = 'featureMatrix.hiddenNodes';

function readStored(): string[] {
  if (typeof window === 'undefined') return [];
  try {
    const parsed = JSON.parse(localStorage.getItem(STORAGE_KEY) ?? '[]');
    return Array.isArray(parsed) ? parsed.filter((v): v is string => typeof v === 'string') : [];
  } catch {
    return [];
  }
}

export interface HiddenNodesApi {
  /** Names of the known nodes the user hid; nodes added later are shown. */
  hidden: Set<string>;
  isHidden: (name: string) => boolean;
  setHidden: (name: string, hidden: boolean) => void;
  showAll: () => void;
}

/**
 * Nodes the user hid from the feature table and its comparisons, kept in this browser like the column
 * order. At least one known node always stays visible.
 */
export function useHiddenNodes(nodeNames: string[]): HiddenNodesApi {
  const [stored, setStored] = useState<string[]>(readStored);

  useEffect(() => {
    if (typeof window === 'undefined') return;
    localStorage.setItem(STORAGE_KEY, JSON.stringify(stored));
  }, [stored]);

  const hidden = useMemo(() => {
    const known = stored.filter((name) => nodeNames.includes(name));
    // Never hide everything, e.g. after the other nodes were deleted.
    return new Set(known.length >= nodeNames.length ? [] : known);
  }, [stored, nodeNames]);

  const isHidden = useCallback((name: string) => hidden.has(name), [hidden]);

  const setHidden = useCallback((name: string, hide: boolean) => {
    setStored((prev) => (hide ? (prev.includes(name) ? prev : [...prev, name]) : prev.filter((n) => n !== name)));
  }, []);

  const showAll = useCallback(() => setStored([]), []);

  return { hidden, isHidden, setHidden, showAll };
}
