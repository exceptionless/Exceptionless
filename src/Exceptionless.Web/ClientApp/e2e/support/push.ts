import { expect, type Page } from '@playwright/test';

interface PushTestWindow extends Window {
    __exceptionlessE2EPush?: {
        connections: number;
        ignoreServerMessages: boolean;
        streams: Set<TransformStreamDefaultController<Uint8Array>>;
    };
}

export async function churnDocumentVisibility(page: Page): Promise<number> {
    await waitForPushConnection(page);
    const reconnectCount = () => page.evaluate(() => (window as PushTestWindow).__exceptionlessE2EPush!.connections);
    const before = await reconnectCount();
    for (let index = 0; index < 30; index++) {
        await setDocumentHidden(page, true);
        await setDocumentHidden(page, false);
    }

    await waitForPushConnection(page);
    await expect.poll(reconnectCount).toBeGreaterThan(before);
    // Observe late work as well as the immediate resume. Each completed reconnect
    // legitimately refreshes active queries; its count depends on response timing.
    await page.waitForTimeout(2_000);
    const reconnects = (await reconnectCount()) - before;
    expect(reconnects).toBeLessThanOrEqual(30);
    return reconnects;
}

/** Drops the messages the server sends during the action, then disconnects the stream so the app has to catch up. */
export async function disconnectPushAfter(page: Page, action: () => Promise<void>): Promise<void> {
    await page.evaluate(() => ((window as PushTestWindow).__exceptionlessE2EPush!.ignoreServerMessages = true));
    await action();
    await page.evaluate(() => {
        const push = (window as PushTestWindow).__exceptionlessE2EPush!;
        push.ignoreServerMessages = false;
        push.streams.forEach((stream) => stream.terminate());
    });
}

export async function dispatchPushMessages(page: Page, messages: unknown[]): Promise<void> {
    await page.evaluate((messages) => {
        const [stream] = (window as PushTestWindow).__exceptionlessE2EPush!.streams;
        if (!stream) {
            throw new Error('No open Exceptionless push stream was captured');
        }

        for (const message of messages) {
            stream.enqueue(new TextEncoder().encode(`data: ${JSON.stringify(message)}\n\n`));
        }
    }, messages);
}

/**
 * Tracks the real push streams of the page. Request-budget tests ignore server messages, so they can dispatch their own
 * without late background-job broadcasts.
 */
export async function installPushTestHarness(page: Page, options: { ignoreServerMessages?: boolean } = {}): Promise<void> {
    await page.addInitScript((ignoreServerMessages) => {
        const push = { connections: 0, ignoreServerMessages, streams: new Set<TransformStreamDefaultController<Uint8Array>>() };
        (window as PushTestWindow).__exceptionlessE2EPush = push;

        // The app streams only when the browser reports HTTP/2, and page.clock.install() hides what it reports.
        if (performance.getEntriesByType('navigation').length === 0) {
            const navigation = { name: window.location.href, nextHopProtocol: 'h2' } as PerformanceNavigationTiming;
            performance.getEntriesByType = (type: string) => (type === 'navigation' ? [navigation] : []);
        }

        const nativeFetch = window.fetch;
        window.fetch = async (input, init) => {
            const response = await nativeFetch(input, init);
            if (!response.body || new URL(response.url).pathname !== '/api/v2/push') {
                return response;
            }

            const body = response.body.pipeThrough(
                new TransformStream<Uint8Array, Uint8Array>({
                    start(stream) {
                        push.connections++;
                        push.streams.add(stream);
                        init!.signal!.addEventListener('abort', () => push.streams.delete(stream));
                    },
                    transform(chunk, stream) {
                        stream.enqueue(push.ignoreServerMessages ? new TextEncoder().encode('data: {}\n\n') : chunk);
                    }
                })
            );
            return new Response(body, response);
        };
    }, options.ignoreServerMessages ?? false);
}

export async function setDocumentHidden(page: Page, hidden: boolean): Promise<void> {
    await page.evaluate((nextHidden) => {
        Object.defineProperty(document, 'hidden', { configurable: true, get: () => nextHidden });
        Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => (nextHidden ? 'hidden' : 'visible') });
        document.dispatchEvent(new Event('visibilitychange'));
        window.dispatchEvent(new Event('visibilitychange'));
    }, hidden);
}

export async function waitForPushConnection(page: Page): Promise<void> {
    await page.waitForFunction(() => (window as PushTestWindow).__exceptionlessE2EPush?.streams.size === 1, undefined, { timeout: 30_000 });
}
