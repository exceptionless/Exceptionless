import { ProblemDetails } from '@foundatiofx/fetchclient';
import { error } from '@sveltejs/kit';
import { render } from '@testing-library/svelte';
import { expect, it, vi } from 'vitest';

import EventPage from './+page.svelte';

interface OverviewProps {
    handleError: (problem: unknown) => Promise<void>;
}

const mocks = vi.hoisted(() => ({ goto: vi.fn(), overview: vi.fn<(anchor: unknown, props: OverviewProps) => void>(), toastError: vi.fn() }));

vi.mock('$app/navigation', () => ({ goto: mocks.goto }));
vi.mock('$app/paths', () => ({ resolve: (path: string) => path.replace('/(app)', '') }));
vi.mock('$app/state', () => ({ page: { params: { eventId: 'event-id' } } }));
vi.mock('svelte-sonner', () => ({ toast: { error: mocks.toastError } }));
vi.mock('#features/events/components/events-overview.svelte', () => ({ default: mocks.overview }));
vi.mock('../../redirect-to-events.svelte.ts', () => ({ getDetailsNavigationOptions: vi.fn(), redirectToEventsWithFilter: vi.fn() }));

function createNotFoundError(): unknown {
    try {
        error(404, 'Not found');
    } catch (notFound) {
        return notFound;
    }
}

function createUnavailableProblem(): ProblemDetails {
    const problem = new ProblemDetails();
    problem.status = 503;
    return problem;
}

it('returns to the event list when the event is missing', async () => {
    // Arrange
    render(EventPage);
    const { handleError } = mocks.overview.mock.lastCall![1];

    // Act
    await handleError(createNotFoundError());

    // Assert
    expect(mocks.toastError).toHaveBeenCalledExactlyOnceWith('The event "event-id" could not be found.');
    expect(mocks.goto).toHaveBeenCalledExactlyOnceWith('/event');
});

it('stays on the page when the event fails to load for a temporary reason', async () => {
    // Arrange
    render(EventPage);
    const { handleError } = mocks.overview.mock.lastCall![1];

    // Act
    await handleError(createUnavailableProblem());

    // Assert
    expect(mocks.toastError).toHaveBeenCalledExactlyOnceWith('Unable to load event details.');
    expect(mocks.goto).not.toHaveBeenCalled();
});
