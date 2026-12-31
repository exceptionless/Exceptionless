import { cleanup, render, screen, waitFor } from '@testing-library/svelte';
import userEvent from '@testing-library/user-event';
import { toast } from 'svelte-sonner';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { ViewProject } from '#features/projects/models.ts';

import ProjectEventLimitCard from './project-event-limit-card.svelte';

const { mutateAsync } = vi.hoisted(() => ({ mutateAsync: vi.fn() }));
vi.mock('#features/projects/api.svelte.ts', () => ({ updateProject: () => ({ mutateAsync }) }));
vi.mock('svelte-sonner', () => ({ toast: { dismiss: vi.fn(), error: vi.fn(), success: vi.fn() } }));

describe('ProjectEventLimitCard', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        mutateAsync.mockReset();
        mutateAsync.mockImplementation(async ({ max_events_per_month }) => ({ id: 'project-id', max_events_per_month: max_events_per_month ?? undefined }));
    });

    afterEach(cleanup);

    it.each([
        { current: undefined, entered: '2500', expected: 2500 },
        { current: 2500, entered: '', expected: null }
    ])('saves $expected when "$entered" is entered', async ({ current, entered, expected }) => {
        // Arrange
        const user = userEvent.setup();
        render(ProjectEventLimitCard, { project: { id: 'project-id', max_events_per_month: current } as ViewProject });
        const input = screen.getByLabelText('Maximum events per month');

        // Act
        await user.clear(input);
        if (entered) {
            await user.type(input, entered);
        }

        await user.click(screen.getByRole('button', { name: 'Save event limit' }));

        // Assert
        await waitFor(() => expect(toast.success).toHaveBeenCalledOnce());
        expect(mutateAsync).toHaveBeenCalledWith({ max_events_per_month: expected });
    });

    it('keeps the edits and reports an error when an older API ignores the limit', async () => {
        // Arrange
        const user = userEvent.setup();
        mutateAsync.mockResolvedValue({ id: 'project-id' });
        render(ProjectEventLimitCard, { project: { id: 'project-id' } as ViewProject });
        const input = screen.getByLabelText<HTMLInputElement>('Maximum events per month');
        await user.type(input, '200');

        // Act
        await user.click(screen.getByRole('button', { name: 'Save event limit' }));

        // Assert
        expect(await screen.findByText(/did not save this limit/)).toBeTruthy();
        expect(input.value).toBe('200');
    });

    it('follows changes made elsewhere after a save', async () => {
        // Arrange
        const user = userEvent.setup();
        const projectWith = (max_events_per_month: number) => ({ id: 'project-id', max_events_per_month }) as ViewProject;
        const { rerender } = render(ProjectEventLimitCard, { project: projectWith(100) });
        const input = screen.getByLabelText<HTMLInputElement>('Maximum events per month');
        await user.clear(input);
        await user.type(input, '200');
        await user.click(screen.getByRole('button', { name: 'Save event limit' }));

        // Act
        await rerender({ project: projectWith(300) });

        // Assert
        await waitFor(() => expect(input.value).toBe('300'));
    });
});
