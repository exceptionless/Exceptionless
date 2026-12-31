import { cleanup, render, screen, waitFor } from '@testing-library/svelte';
import userEvent from '@testing-library/user-event';
import { toast } from 'svelte-sonner';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { ViewProject } from '#features/projects/models.ts';

import ProjectEventLimitCard from './project-event-limit-card.svelte';

const { mutateAsync } = vi.hoisted(() => ({ mutateAsync: vi.fn() }));
vi.mock('#features/projects/api.svelte.ts', () => ({ updateProject: () => ({ mutateAsync }) }));
vi.mock('svelte-sonner', () => ({ toast: { dismiss: vi.fn(), error: vi.fn(), success: vi.fn() } }));

/** The API leaves out a limit that is not set. */
function withoutNulls(changes: object) {
    return Object.fromEntries(Object.entries(changes).filter(([, setting]) => setting !== null));
}

describe('ProjectEventLimitCard', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        mutateAsync.mockReset();
        mutateAsync.mockImplementation(async (changes) => ({ id: 'project-id', ...withoutNulls(changes) }));
    });

    afterEach(cleanup);

    it.each([
        { current: undefined, entered: '2500', expected: 2500, label: 'Maximum events per month', property: 'max_events_per_month' },
        { current: 2500, entered: '', expected: null, label: 'Maximum events per month', property: 'max_events_per_month' },
        { current: undefined, entered: '25', expected: 25, label: "Maximum percentage of the organization's events", property: 'max_events_percent' },
        { current: 25, entered: '', expected: null, label: "Maximum percentage of the organization's events", property: 'max_events_percent' }
    ])('saves $property as $expected when "$entered" is entered', async ({ current, entered, expected, label, property }) => {
        // Arrange
        const user = userEvent.setup();
        render(ProjectEventLimitCard, { project: { id: 'project-id', [property]: current } as unknown as ViewProject });
        const input = screen.getByLabelText(label);

        // Act
        await user.clear(input);
        if (entered) {
            await user.type(input, entered);
        }

        await user.click(screen.getByRole('button', { name: 'Save event limit' }));

        // Assert
        await waitFor(() => expect(toast.success).toHaveBeenCalledOnce());
        expect(mutateAsync).toHaveBeenCalledWith({ [property]: expected });
    });

    it('leaves out a limit that someone else changed during the edit', async () => {
        // Arrange
        const user = userEvent.setup();
        const { rerender } = render(ProjectEventLimitCard, { project: { id: 'project-id' } as ViewProject });
        await user.type(screen.getByLabelText('Maximum events per month'), '200');
        await rerender({ project: { id: 'project-id', max_events_percent: 10 } as ViewProject });

        // Act
        await user.click(screen.getByRole('button', { name: 'Save event limit' }));

        // Assert
        await waitFor(() => expect(mutateAsync).toHaveBeenCalledWith({ max_events_per_month: 200 }));
    });

    it('keeps the edits and reports an error when an older API ignores the percentage', async () => {
        // Arrange
        const user = userEvent.setup();
        mutateAsync.mockResolvedValue({ id: 'project-id', max_events_per_month: 200 });
        render(ProjectEventLimitCard, { project: { id: 'project-id', max_events_per_month: 200 } as ViewProject });
        const input = screen.getByLabelText<HTMLInputElement>("Maximum percentage of the organization's events");
        await user.type(input, '10');

        // Act
        await user.click(screen.getByRole('button', { name: 'Save event limit' }));

        // Assert
        expect(await screen.findByText(/did not save these changes/)).toBeTruthy();
        expect(input.value).toBe('10');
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
