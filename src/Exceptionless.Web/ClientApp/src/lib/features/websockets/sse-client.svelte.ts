import { SvelteURL } from 'svelte/reactivity';

import { getApiUrl } from '#shared/api/urls.ts';
import { DocumentVisibility } from '#shared/document-visibility.svelte.ts';

// The server sends an event as soon as a stream opens and at least every 15 seconds after that.
const OPEN_TIMEOUT = 10_000;
const IDLE_TIMEOUT = 45_000;
const MAX_RECONNECT_DELAY = 30_000;

export interface SseClientOptions {
    onMessage: (data: string) => void;
    onOpen: (mayHaveMissedMessages: boolean) => void;
    /** Streaming can't work here: the server doesn't offer it, or a proxy holds back the response. */
    onUnsupported: () => void;
}

type StreamResult = 'disconnected' | 'unauthorized' | 'unsupported';

/** Streams push messages while the page is visible. Create it in an effect, which closes the stream when it ends. */
export class SseClient {
    private failedAttempts = 0;
    private hasConnectedBefore = false;
    private mayHaveMissedMessages = false;
    private terminalAuthFailure = false;

    constructor(
        private readonly accessToken: string,
        private readonly options: SseClientOptions
    ) {
        const visibility = new DocumentVisibility();

        $effect(() => {
            if (!visibility.visible) {
                this.mayHaveMissedMessages = true;
                return;
            }

            if (this.terminalAuthFailure) {
                return;
            }

            const abortController = new AbortController();
            void this.connect(abortController.signal);
            return () => abortController.abort();
        });
    }

    private async connect(signal: AbortSignal): Promise<void> {
        while (!signal.aborted) {
            const result = await this.readStream(signal);
            if (result === 'unauthorized') {
                this.terminalAuthFailure = true; // A new token creates a new client
                return; // Let the auth system handle redirect to login
            }

            if (signal.aborted) {
                return;
            }

            if (result === 'unsupported') {
                this.options.onUnsupported();
                return;
            }

            this.mayHaveMissedMessages = true;

            // Up to 1s, 2s, 4s, 8s, 16s, max 30s. The random part keeps clients from all reconnecting at once after a deploy.
            const delay = Math.min(1000 * 2 ** this.failedAttempts, MAX_RECONNECT_DELAY) * (0.5 + Math.random() / 2);
            this.failedAttempts++;
            await new Promise((resolve) => setTimeout(resolve, delay));
        }
    }

    private async readStream(signal: AbortSignal): Promise<StreamResult> {
        const request = new AbortController();
        signal.addEventListener('abort', () => request.abort(), {
            signal: request.signal
        });
        let timeoutId = setTimeout(() => request.abort(), OPEN_TIMEOUT);
        let isOpen = false;

        try {
            const response = await fetch(getApiUrl('push'), {
                headers: {
                    Authorization: `Bearer ${this.accessToken}`
                },
                signal: request.signal
            });

            if (response.status === 401) {
                return 'unauthorized';
            }

            if (response.status === 429 || response.status >= 500) {
                return 'disconnected';
            }

            if (!response.body || !response.headers.get('Content-Type')?.startsWith('text/event-stream')) {
                return 'unsupported';
            }

            const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
            let buffer = '';

            while (true) {
                const { done, value } = await reader.read();
                if (done) {
                    return 'disconnected';
                }

                clearTimeout(timeoutId);
                timeoutId = setTimeout(() => request.abort(), IDLE_TIMEOUT);

                const events = (buffer + value).split('\n\n');
                buffer = events.pop() ?? '';

                for (const event of events) {
                    if (isOpen) {
                        // Only a stream that keeps delivering resets the backoff, not one that is cut right after it opens.
                        this.failedAttempts = 0;
                    } else {
                        isOpen = true;
                        this.options.onOpen(this.mayHaveMissedMessages);
                        this.hasConnectedBefore = true;
                    }

                    this.options.onMessage(event.slice('data: '.length));
                }
            }
        } catch {
            // Once a stream has opened here, a response that stalls is a network problem.
            return request.signal.aborted && !this.hasConnectedBefore ? 'unsupported' : 'disconnected';
        } finally {
            clearTimeout(timeoutId);
            request.abort(); // Releases the connection of a response that wasn't read to its end
        }
    }
}

/**
 * Whether the browser is known to reach a URL over HTTP/2 or HTTP/3. Over HTTP/1.1 it opens only six connections per host
 * for all its windows together, and streams count toward that limit, so a few visible windows would block every other
 * request. WebSockets don't count. The browser hides the protocol of another origin, so a separate API is never known.
 */
export function isMultiplexed(url: string): boolean {
    const { origin } = new SvelteURL(url, window.location.href);
    const entries = [...performance.getEntriesByType('navigation'), ...performance.getEntriesByType('resource')] as PerformanceResourceTiming[];

    return entries.some((entry) => entry.name.startsWith(`${origin}/`) && ['h2', 'h3'].includes(entry.nextHopProtocol));
}
