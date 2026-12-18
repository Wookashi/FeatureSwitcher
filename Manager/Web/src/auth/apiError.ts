/** Error code the Manager returns when a node rejected the Manager's request signature. */
export const NODE_SIGNATURE_REJECTED = 'NodeRejectedSignature';

/** A failed API call, carrying the message and code the Manager sent (when it sent one). */
export class ApiError extends Error {
  readonly status: number;
  readonly code?: string;

  constructor(message: string, status: number, code?: string) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.code = code;
  }
}

export function isNodeSignatureRejected(err: unknown): boolean {
  return err instanceof ApiError && err.code === NODE_SIGNATURE_REJECTED;
}

/**
 * Builds an ApiError from a non-OK response: the Manager's `{ error, code }` JSON when present, a
 * short plain-text body otherwise (e.g. "Node unreachable"), and the bare HTTP status as a last resort.
 */
export async function toApiError(response: Response): Promise<ApiError> {
  const fallback = `HTTP ${response.status}`;
  let text = '';
  try {
    text = await response.text();
  } catch {
    return new ApiError(fallback, response.status);
  }

  try {
    const data = JSON.parse(text) as { error?: unknown; code?: unknown };
    if (data && typeof data.error === 'string' && data.error.length > 0) {
      return new ApiError(data.error, response.status, typeof data.code === 'string' ? data.code : undefined);
    }
  } catch {
    // Not JSON; fall through to plain text.
  }

  const plain = text.trim();
  if (plain.length > 0 && plain.length <= 300 && !plain.startsWith('<')) {
    return new ApiError(plain, response.status);
  }
  return new ApiError(fallback, response.status);
}
