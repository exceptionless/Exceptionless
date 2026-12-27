import { ProblemDetails } from '@foundatiofx/fetchclient';
import { render, screen } from '@testing-library/svelte';
import { createRawSnippet, tick } from 'svelte';
import { expect, it, vi } from 'vitest';

import StackPage from './+page.svelte';

const mocks = vi.hoisted(() => ({ goto: vi.fn(), query: undefined as unknown }));
const stackQuery = $state({
    data: { id: 'stack-id', project_id: 'project-id' },
    error: null as null | ProblemDetails,
    isError: false,
    isSuccess: true
});
mocks.query = stackQuery;

vi.mock('$app/navigation', () => ({ goto: mocks.goto }));
vi.mock('$app/state', () => ({ page: { params: { projectId: 'project-id', stackId: 'stack-id' } } }));
vi.mock('svelte-sonner', () => ({ toast: { error: vi.fn() } }));
vi.mock('#features/stacks/api.svelte.ts', () => ({ getStackQuery: () => mocks.query }));
vi.mock('#features/stacks/components/stack-details.svelte', () => ({
    default: createRawSnippet(() => ({ render: () => '<p>Stack details</p>' }))
}));
vi.mock('../../../../redirect-to-events.svelte.ts', () => ({ getDetailsNavigationOptions: vi.fn(), redirectToEventsWithFilter: vi.fn() }));

it('keeps showing the stack when a refresh fails', async () => {
    // Arrange
    render(StackPage);
    const details = screen.getByText('Stack details');

    // Act
    Object.assign(stackQuery, { error: new ProblemDetails(), isError: true, isSuccess: false });
    await tick();

    // Assert
    expect(details.isConnected).toBe(true);
    expect(mocks.goto).not.toHaveBeenCalled();
});
