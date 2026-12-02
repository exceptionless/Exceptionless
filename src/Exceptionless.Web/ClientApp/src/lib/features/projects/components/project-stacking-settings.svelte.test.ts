import { cleanup, render, screen, waitFor } from '@testing-library/svelte';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';

const mocks = vi.hoisted(() => ({
    getProjectStacking: vi.fn(),
    getProjectStackingPreview: vi.fn(),
    mutateAsync: vi.fn(),
    updateProjectStacking: vi.fn()
}));

vi.mock('#features/projects/api.svelte.ts', () => ({
    getProjectStacking: mocks.getProjectStacking,
    getProjectStackingPreview: mocks.getProjectStackingPreview,
    updateProjectStacking: mocks.updateProjectStacking
}));
vi.mock('svelte-sonner', () => ({ toast: { error: vi.fn(), success: vi.fn() } }));

import { toast } from 'svelte-sonner';

import ProjectStackingSettings from './project-stacking-settings.svelte';

const versions = [
    { description: 'The original algorithm.', name: 'Legacy', version: 1 },
    { description: 'Groups errors by where they happened.', name: 'Platform-aware', version: 2 }
];
const preview = {
    events_sampled: 1000,
    merged_stacks: 3,
    merges: [
        [
            { id: '507f1f77bcf86cd799439011', title: 'Merge A' },
            { id: '507f1f77bcf86cd799439012', title: 'Merge B' }
        ]
    ],
    split_stacks: 1,
    splits: [{ new_stack_count: 2, stack: { id: '507f1f77bcf86cd799439013', title: 'Split C' } }],
    stacks_after: 8,
    stacks_before: 10,
    version: 2
};

function arrange(stacking: object) {
    mocks.getProjectStacking.mockReturnValue({ data: stacking, isError: false });
    mocks.getProjectStackingPreview.mockReturnValue({ data: preview, isError: false, isPending: false });
    mocks.updateProjectStacking.mockReturnValue({ isPending: false, mutateAsync: mocks.mutateAsync });
    mocks.mutateAsync.mockResolvedValue({});
}

describe('ProjectStackingSettings', () => {
    afterEach(() => {
        cleanup();
        vi.resetAllMocks();
    });

    it('shows the current version and only offers older versions when already on the latest', () => {
        // Arrange
        arrange({ latest_version: 2, version: 2, versions });

        // Act
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Assert
        expect(screen.getByText('Platform-aware')).toBeVisible();
        expect(screen.queryByRole('button', { name: 'Upgrade stacking' })).toBeNull();
        expect(screen.getByRole('button', { name: 'Switch to Legacy' })).toBeVisible();
        expect(screen.queryByText(/new stacks don't send new error notifications/)).toBeNull();
    });

    it('previews the change with example stacks and confirms it', async () => {
        // Arrange
        arrange({ latest_version: 2, version: 1, versions });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Act
        await user.click(screen.getByRole('button', { name: 'Upgrade stacking' }));

        // Assert
        const dialog = await screen.findByRole('dialog');
        expect(dialog).toHaveTextContent('Sampled 1,000 events');
        expect(dialog).toHaveTextContent('Stacks: 10 to 8');
        expect(dialog).toHaveTextContent('3 merged, 1 split');
        expect(screen.getByRole('link', { name: 'Merge A' }).getAttribute('href')).toContain('507f1f77bcf86cd799439011');
        expect(screen.getByRole('link', { name: 'Split C' })).toBeVisible();
        expect(mocks.mutateAsync).not.toHaveBeenCalled();

        // Act
        await user.click(screen.getByRole('button', { name: 'Change stacking' }));

        // Assert
        await waitFor(() => expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ version: 2 }));
    });

    it('limits the examples to five merged groups', async () => {
        // Arrange
        const merges = Array.from({ length: 8 }, (_, i) => [{ id: `507f1f77bcf86cd79943901${i}`, title: `Group ${i}` }]);
        arrange({ latest_version: 2, version: 1, versions });
        mocks.getProjectStackingPreview.mockReturnValue({ data: { ...preview, merges }, isError: false, isPending: false });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Act
        await user.click(screen.getByRole('button', { name: 'Upgrade stacking' }));

        // Assert
        await screen.findByRole('dialog');
        expect(screen.getAllByRole('link', { name: /Group/ })).toHaveLength(5);
    });

    it('explains the notification hold after a change and switches to another version', async () => {
        // Arrange
        arrange({ latest_version: 2, notifications_held_until_utc: '2027-01-15T00:00:00Z', version: 2, version_changed_utc: '2027-01-14T00:00:00Z', versions });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Act
        await user.click(screen.getByRole('button', { name: 'Switch to Legacy' }));
        await screen.findByRole('dialog');
        await user.click(screen.getByRole('button', { name: 'Change stacking' }));

        // Assert
        expect(screen.getByText(/new stacks don't send new error notifications/)).toBeVisible();
        expect(screen.queryByRole('button', { name: 'Upgrade stacking' })).toBeNull();
        await waitFor(() => expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ version: 1 }));
    });

    it('keeps save disabled until the rules change, then saves them', async () => {
        // Arrange
        arrange({ latest_version: 2, rules: 'path:**/legacy/** -app', version: 2, versions });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        const save = screen.getByRole('button', { name: 'Save rules' });
        const textarea = screen.getByLabelText('Stacking Rules');

        // Assert
        expect(save).toBeDisabled();
        expect(textarea).toHaveValue('path:**/legacy/** -app');
        expect(screen.queryByText(/Rules only apply to Platform-aware/)).toBeNull();

        // Act
        await user.clear(textarea);
        await user.type(textarea, 'type:*Http* -> http');
        await user.click(save);

        // Assert
        await waitFor(() => expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ rules: 'type:*Http* -> http' }));
        expect(toast.success).toHaveBeenCalled();
    });

    it('notes that rules only apply to Platform-aware stacking on version 1', () => {
        // Arrange
        arrange({ latest_version: 2, version: 1, versions });

        // Act
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Assert
        expect(screen.getByText(/Rules only apply to Platform-aware/)).toBeVisible();
    });

    it('shows each rule error from a 422 under the textarea', async () => {
        // Arrange
        arrange({ latest_version: 2, version: 2, versions });
        mocks.mutateAsync.mockRejectedValue({
            errors: { rules: ['Line 2: unknown matcher "foo".', 'Line 5: missing action.'] },
            status: 422
        });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Act
        await user.type(screen.getByLabelText('Stacking Rules'), 'bad');
        await user.click(screen.getByRole('button', { name: 'Save rules' }));

        // Assert
        expect(await screen.findByText('Line 2: unknown matcher "foo".')).toBeVisible();
        expect(screen.getByText('Line 5: missing action.')).toBeVisible();
        expect(toast.error).not.toHaveBeenCalled();
    });
});
