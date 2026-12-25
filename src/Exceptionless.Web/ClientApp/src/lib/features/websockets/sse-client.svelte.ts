import { SvelteURL } from 'svelte/reactivity';

import { getApiUrl } from '#shared/api/urls.ts';
import { DocumentVisibility } from '#shared/document-visibility.svelte.ts';

// The server sends an event as soon as a stream opens and at least every 15 seconds after that.
const OPEN_TIMEOUT = 10_000;
const IDLE_TIMEOUT = 45_000;
const MAX_RECONNECT_DELAY = 30_000;

export interface SseClientOptions {
    onMessage: (data: string) => void;
    onOpen: (isReconnect: boolean) => void;
    /** Streaming can't work here: the server doesn't offer it, or a proxy holds back the response. */
    onUnsupported: () => void;
}

type StreamResult = 'disconnected' | 'unauthorized' | 'unsupported';

/** Streams push messages while the page is visible. Create it in an effect, which closes the stream when it ends. */
export class SseClient {
    private failedAttempts = 0;
    private hasConnectedBefore = false;

    constructor(
        private readonly accessToken: string,
        private readonly options: SseClientOptions
    ) {
        const visibility = new DocumentVisibility();

        $effect(() => {
            if (!visibility.visible) {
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
            if (signal.aborted || result === 'unauthorized') {
                return; // Let the auth system handle redirect to login
            }

            if (result === 'unsupported') {
                this.options.onUnsupported();
                return;
            }

            // Up to 1s, 2s, 4s, 8s, 16s, max 30s. The random part keeps clients from all reconnecting at once after a deploy.
            const delay = Math.min(1000 * 2 ** this.failedAttempts, MAX_RECONNECT_DELAY) * (0.5 + Math.random() / 2);
            this.failedAttempts++;
            await new Promise((resolve) => setTimeout(resolve, delay));
        }
    }

    private async readStream(signal: AbortSignal): Promise<StreamResult> {
        const timeout = new AbortController();
        let timeoutId = setTimeout(() => timeout.abort(), OPEN_TIMEOUT);
        let isOpen = false;

        try {
            const response = await fetch(getApiUrl('push'), {
                headers: {
                    Accept: 'text/event-stream',
                    Authorization: `Bearer ${this.accessToken}`
                },
                signal: AbortSignal.any([signal, timeout.signal])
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
                timeoutId = setTimeout(() => timeout.abort(), IDLE_TIMEOUT);

                const events = (buffer + value).split('\n\n');
                buffer = events.pop() ?? '';

                for (const event of events) {
                    if (isOpen) {
                        // Only a stream that keeps delivering resets the backoff, not one that is cut right after it opens.
                        this.failedAttempts = 0;
                    } else {
                        isOpen = true;
                        this.options.onOpen(this.hasConnectedBefore);
                        this.hasConnectedBefore = true;
                    }

                    this.options.onMessage(event.slice('data: '.length));
                }
            }
        } catch {
            return timeout.signal.aborted && !isOpen ? 'unsupported' : 'disconnected';
        } finally {
            clearTimeout(timeoutId);
            timeout.abort(); // Releases the connection of a response that wasn't read to its end
        }
    }
}

/**
 * Over HTTP/1.1 a browser opens only six connections per host for all its windows together. Streams count toward that
 * limit, so a few visible windows would block every other request. WebSockets don't count.
 */
export function isLimitedToHttp1(url: string): boolean {
    const { origin, protocol } = new SvelteURL(url, window.location.href);
    const resources = performance.getEntriesByType('resource') as PerformanceResourceTiming[];

    // Browsers only use HTTP/2 with HTTPS.
    return protocol === 'http:' || resources.some((resource) => resource.name.startsWith(`${origin}/`) && resource.nextHopProtocol === 'http/1.1');
}
