import { flushSync } from 'svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { isMultiplexed, SseClient } from './sse-client.svelte.ts';

const KEEP_ALIVE = 'data: {}\n\n';

class TestStream {
    public readonly response: Response;

    public get aborted(): boolean {
        return this.signal.aborted;
    }

    private controller!: ReadableStreamDefaultController<Uint8Array>;

    constructor(private readonly signal: AbortSignal) {
        const body = new ReadableStream<Uint8Array>({ start: (controller) => void (this.controller = controller) });
        signal.addEventListener('abort', () => this.controller.error(signal.reason));
        this.response = new Response(body, { headers: { 'Content-Type': 'text/event-stream' } });
    }

    public async end(): Promise<void> {
        this.controller.close();
        await settle();
    }

    public async send(text: string): Promise<void> {
        this.controller.enqueue(new TextEncoder().encode(text));
        await settle();
    }
}

describe('isMultiplexed', () => {
    const API_URL = 'https://app.localhost/api/v2/push';

    afterEach(() => {
        vi.unstubAllGlobals();
    });

    it.each([
        ['a page loaded over HTTP/2', 'navigation', 'https://app.localhost/stack', 'h2', true],
        ['a resource loaded over HTTP/3', 'resource', 'https://app.localhost/_app/env.js', 'h3', true],
        ['HTTP/1.1', 'navigation', 'https://app.localhost/stack', 'http/1.1', false],
        ['a hidden or unknown protocol', 'resource', API_URL, '', false],
        ['HTTP/2 on another origin', 'resource', 'https://app.localhost.test/widget.js', 'h2', false]
    ])('handles %s', (_, type, name, nextHopProtocol, expected) => {
        // Arrange
        vi.stubGlobal('performance', { getEntriesByType: (entryType: string) => (entryType === type ? [{ name, nextHopProtocol }] : []) });

        // Act
        const result = isMultiplexed(API_URL);

        // Assert
        expect(result).toBe(expected);
    });
});

describe('SseClient', () => {
    const fetchMock = vi.fn<typeof fetch>();
    const options = { onMessage: vi.fn(), onOpen: vi.fn(), onUnsupported: vi.fn() };
    let streams: TestStream[];
    let stop: () => void;

    beforeEach(() => {
        vi.useFakeTimers();
        vi.spyOn(Math, 'random').mockReturnValue(1);
        vi.stubGlobal('fetch', fetchMock);
        streams = [];
        fetchMock.mockImplementation(async (_, init) => {
            const stream = new TestStream(init!.signal!);
            streams.push(stream);
            return stream.response;
        });
    });

    afterEach(() => {
        stop();
        vi.unstubAllGlobals();
        vi.restoreAllMocks();
        vi.useRealTimers();
    });

    async function start(): Promise<void> {
        stop = $effect.root(() => {
            new SseClient('test-token', options);
        });
        flushSync();
        await settle();
    }

    it('opens on the first event and reassembles messages split across chunks', async () => {
        // Arrange
        await start();
        const openedBeforeFirstEvent = options.onOpen.mock.calls.length;

        // Act
        await streams[0]!.send(KEEP_ALIVE);
        await streams[0]!.send('data: {"type":"Stack');
        await streams[0]!.send('Changed"}\n\ndata: {"type":"PlanChanged"}\n');
        await streams[0]!.send('\n');

        // Assert
        expect(openedBeforeFirstEvent).toBe(0);
        expect(options.onOpen.mock.calls).toEqual([[false]]);
        expect(options.onMessage.mock.calls).toEqual([['{}'], ['{"type":"StackChanged"}'], ['{"type":"PlanChanged"}']]);
        expect(fetchMock.mock.calls[0]![0]).toBe('/api/v2/push');
        expect(fetchMock.mock.calls[0]![1]!.headers).toMatchObject({ Authorization: 'Bearer test-token' });
    });

    it.each([
        ['the server is unreachable', () => Promise.reject(new TypeError('Failed to fetch'))],
        ['the server is starting', () => Promise.resolve(new Response(null, { status: 503 }))],
        ['requests are throttled', () => Promise.resolve(new Response(null, { status: 429 }))]
    ])('backs off to 30 seconds while %s', async (_, respond) => {
        // Arrange
        const attempts: number[] = [];
        fetchMock.mockImplementation(() => {
            attempts.push(Date.now());
            return respond();
        });

        // Act
        await start();
        await vi.advanceTimersByTimeAsync(91_000);

        // Assert
        const delays = attempts.slice(1).map((attempt, index) => (attempt - attempts[index]!) / 1000);
        expect(delays).toEqual([1, 2, 4, 8, 16, 30, 30]);
        expect(options.onUnsupported).not.toHaveBeenCalled();
    });

    it('resets the backoff only after a stream delivers more than its first event', async () => {
        // Arrange
        await start();
        await streams[0]!.send(KEEP_ALIVE);
        await streams[0]!.end();
        await vi.advanceTimersByTimeAsync(1000);

        // Act
        await streams[1]!.send(KEEP_ALIVE);
        await streams[1]!.end();
        await vi.advanceTimersByTimeAsync(1999);
        const streamsBeforeSecondDelay = streams.length;
        await vi.advanceTimersByTimeAsync(1);
        await streams[2]!.send(KEEP_ALIVE + KEEP_ALIVE);
        await streams[2]!.end();
        await vi.advanceTimersByTimeAsync(1000);

        // Assert
        expect(streamsBeforeSecondDelay).toBe(2);
        expect(streams).toHaveLength(4);
        expect(options.onOpen.mock.calls).toEqual([[false], [true], [true]]);
    });

    it('keeps streaming when keepalives stop and the next attempt stalls', async () => {
        // Arrange
        await start();
        await streams[0]!.send(KEEP_ALIVE);
        await vi.advanceTimersByTimeAsync(44_999);
        await streams[0]!.send(KEEP_ALIVE);

        // Act
        await vi.advanceTimersByTimeAsync(44_999);
        const abortedWithKeepAlive = streams[0]!.aborted;
        await vi.advanceTimersByTimeAsync(1);
        await vi.advanceTimersByTimeAsync(1000);
        await vi.advanceTimersByTimeAsync(10_000);
        await vi.advanceTimersByTimeAsync(2000);

        // Assert
        expect(abortedWithKeepAlive).toBe(false);
        expect(streams.map((stream) => stream.aborted)).toEqual([true, true, false]);
        expect(options.onUnsupported).not.toHaveBeenCalled();
    });

    it('stops when the token is rejected, even after the page was hidden', async () => {
        // Arrange
        fetchMock.mockImplementation(async () => new Response(null, { status: 401 }));

        // Act
        await start();
        await vi.advanceTimersByTimeAsync(60_000);
        setHidden(true);
        setHidden(false);
        await vi.advanceTimersByTimeAsync(60_000);

        // Assert
        expect(fetchMock).toHaveBeenCalledOnce();
        expect(options.onUnsupported).not.toHaveBeenCalled();
    });

    it.each([
        ['the endpoint is missing', new Response(null, { status: 404 })],
        ['an older server returns the app page', new Response('<html></html>', { headers: { 'Content-Type': 'text/html' } })],
        ['a proxy holds back the first event', undefined]
    ])('reports streaming as unsupported once when %s', async (_, response) => {
        // Arrange
        if (response) {
            fetchMock.mockResolvedValue(response);
        }

        // Act
        await start();
        await vi.advanceTimersByTimeAsync(60_000);

        // Assert
        expect(options.onUnsupported).toHaveBeenCalledOnce();
        expect(fetchMock).toHaveBeenCalledOnce();
        expect(fetchMock.mock.calls[0]![1]!.signal!.aborted).toBe(true);
    });

    it.each([
        [
            'the first attempt fails',
            async () => {
                fetchMock.mockResolvedValueOnce(new Response(null, { status: 503 }));
                await start();
                await vi.advanceTimersByTimeAsync(1000);
            }
        ],
        [
            'the page starts hidden',
            async () => {
                setHidden(true);
                await start();
                setHidden(false);
                await settle();
            }
        ]
    ])('reports possibly missed messages on the first open when %s', async (_, arrange) => {
        // Arrange
        await arrange();

        // Act
        await streams[0]!.send(KEEP_ALIVE);

        // Assert
        expect(options.onOpen.mock.calls).toEqual([[true]]);
    });

    it('closes while the page is hidden and reports a reconnect when it is visible again', async () => {
        // Arrange
        await start();
        await streams[0]!.send(KEEP_ALIVE);

        // Act
        setHidden(true);
        const closedWhenHidden = streams[0]!.aborted;
        await vi.advanceTimersByTimeAsync(60_000);
        const streamsWhileHidden = streams.length;
        setHidden(false);
        await settle();
        await streams[1]!.send(KEEP_ALIVE);

        // Assert
        expect(closedWhenHidden).toBe(true);
        expect(streamsWhileHidden).toBe(1);
        expect(options.onOpen.mock.calls).toEqual([[false], [true]]);
    });

    it.each([
        ['before the stream opens', async () => {}],
        [
            'while waiting to reconnect',
            async () => {
                await streams[0]!.send(KEEP_ALIVE);
                await streams[0]!.end();
            }
        ]
    ])('stops for good when its effect ends %s', async (_, arrange) => {
        // Arrange
        await start();
        await arrange();

        // Act
        stop();
        await vi.advanceTimersByTimeAsync(60_000);

        // Assert
        expect(streams).toHaveLength(1);
        expect(options.onUnsupported).not.toHaveBeenCalled();
    });
});

function setHidden(hidden: boolean): void {
    vi.spyOn(document, 'hidden', 'get').mockReturnValue(hidden);
    document.dispatchEvent(new Event('visibilitychange'));
    flushSync();
}

async function settle(): Promise<void> {
    await vi.advanceTimersByTimeAsync(0);
}
