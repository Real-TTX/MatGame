// MatGame SDK · request.js – a JSON request that ends: fetch alone waits as long as the network does (a train, the sign-in page of a hotel).

/**
 * fetch(url, options) → { response, data }: the answer and its JSON (null when it is none). Rejects when there was no complete answer within `patience`
 * milliseconds; a large body gets another second for every 16 KB, a save must reach the master over a slow network too.
 */
export async function request(url, options, patience) {
    const limit = patience + Math.ceil((options.body?.length ?? 0) / 16);
    // a browser without AbortSignal.timeout (before 2022) waits as it always did
    const response = await fetch(url, { ...options, signal: AbortSignal.timeout?.(limit) });
    const data = response.status === 204 ? null : await response.json().catch(error => {
        // by its name: WebKit's is a DOMException, not the SyntaxError of the language
        if (error?.name === 'SyntaxError') return null;
        // the connection broke while reading: that is no answer, not an empty one
        throw error;
    });
    return { response, data };
}

/** The master (or the proxy before it) is there but cannot answer now: too many requests, a restart, an error on its side. Trying again helps. */
export const unavailable = status => status === 429 || status >= 500;
