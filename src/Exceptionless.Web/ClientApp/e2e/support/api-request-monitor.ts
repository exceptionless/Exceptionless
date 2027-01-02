import { expect, type Page, type Request, type Response } from '@playwright/test';

const QUIET_PERIOD_MS = 500;

// The browser SDK reports its own events during navigation. These requests are
// unrelated to the application queries that the navigation tests monitor.
export function isApplicationApiRequest(request: Request): boolean {
    const path = new URL(request.url()).pathname;
    if (!path.startsWith('/api/v2/')) {
        return false;
    }

    return !(
        (request.method() === 'POST' && path === '/api/v2/events') ||
        (request.method() === 'GET' && path === '/api/v2/events/session/heartbeat') ||
        (request.method() === 'GET' && path === '/api/v2/projects/config')
    );
}

export async function openStackDetail(page: Page, path: string, projectId: string): Promise<void> {
    const [response] = await Promise.all([waitForProjectUserCountResponse(page, projectId), page.goto(path)]);
    expect(response.ok()).toBe(true);
    expect(await response.finished()).toBeNull();
    await expect(page.getByRole('tab', { name: 'Overview' })).toBeVisible();
}

export function trackPendingApiRequests(page: Page): { waitForPendingRequests: () => Promise<void> } {
    const pendingRequests = new Set<Request>();
    let lastActivity = 0;
    const complete = (request: Request) => {
        if (pendingRequests.delete(request)) {
            lastActivity = Date.now();
        }
    };
    page.on('request', (request) => {
        if (isApplicationApiRequest(request)) {
            pendingRequests.add(request);
            lastActivity = Date.now();
        }
    });
    page.on('requestfinished', complete);
    page.on('requestfailed', complete);

    return {
        // One request can start the next: a changed user reloads the user, then Exie access. Nothing is pending for a
        // moment in between, so the requests are only finished once none has started or ended for a while.
        waitForPendingRequests: async () => {
            await expect
                .poll(
                    () => {
                        const pending = Array.from(pendingRequests, (request) => `${request.method()} ${request.url()}`);
                        return pending.length === 0 && Date.now() - lastActivity < QUIET_PERIOD_MS ? ['a request just finished'] : pending;
                    },
                    {
                        intervals: [100],
                        message: 'Application API requests should finish before the next full-page navigation',
                        timeout: 30_000
                    }
                )
                .toEqual([]);
        }
    };
}

export function waitForEventDetailResponses(page: Page, eventId: string, stackId: string, projectId: string): Promise<Response[]> {
    const eventResponse = page.waitForResponse((response) => {
        const url = new URL(response.url());
        return url.pathname === `/api/v2/events/${eventId}` && url.searchParams.get('expected_stack_id') === stackId;
    });
    return Promise.all([eventResponse, waitForProjectUserCountResponse(page, projectId)]);
}

function waitForProjectUserCountResponse(page: Page, projectId: string): Promise<Response> {
    return page.waitForResponse((response) => {
        const url = new URL(response.url());
        return url.pathname === `/api/v2/projects/${projectId}/events/count` && url.searchParams.get('aggregations') === 'cardinality:user';
    });
}
