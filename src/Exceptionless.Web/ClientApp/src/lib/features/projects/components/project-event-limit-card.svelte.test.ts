import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { type ProjectIngestLimit, ProjectIngestLimitType, type ViewProject } from '#generated/api.ts';

const mutateAsync = vi.hoisted(() => vi.fn());

vi.mock('#features/projects/api.svelte.ts', () => ({ updateProject: () => ({ mutateAsync }) }));
vi.mock('svelte-sonner', () => ({ toast: { dismiss: vi.fn(), error: vi.fn(), success: vi.fn() } }));

import ProjectEventLimitCard from './project-event-limit-card.svelte';

function projectWith(ingest_limit: ProjectIngestLimit | undefined) {
    return { id: 'project-id', ingest_limit } as ViewProject;
}

describe('ProjectEventLimitCard', () => {
    beforeEach(() => {
        mutateAsync.mockReset();
        mutateAsync.mockResolvedValue(undefined);
    });

    afterEach(cleanup);

    it.each([
        ['fixed', { fixed_limit: 500, type: ProjectIngestLimitType.Fixed }, 'Events per month', '1.5', '250', { fixed_limit: 250, type: 0 }],
        [
            'percentage',
            { percent_of_organization_limit: 50, type: ProjectIngestLimitType.PercentOfOrganizationLimit },
            'Percentage',
            '100.1',
            '7.5',
            { percent_of_organization_limit: 7.5, type: 1 }
        ]
    ])('rejects an invalid %s limit before saving a valid one', async (_, limit, label, invalid, valid, expected) => {
        // Arrange
        render(ProjectEventLimitCard, { hasOrganizationLimit: true, project: projectWith(limit) });
        const input = screen.getByLabelText<HTMLInputElement>(label);
        const save = screen.getByRole('button', { name: 'Save event limit' });

        // Act
        await fireEvent.input(input, { target: { value: invalid } });
        await fireEvent.click(save);

        // Assert
        await waitFor(() => expect(input.getAttribute('aria-invalid')).toBe('true'));
        expect(mutateAsync).not.toHaveBeenCalled();

        // Act
        await fireEvent.input(input, { target: { value: valid } });
        await fireEvent.click(save);

        // Assert
        await waitFor(() => expect(mutateAsync).toHaveBeenCalledExactlyOnceWith({ ingest_limit: expected }));
    });
});
