import { cleanup, render, screen, waitFor, within } from '@testing-library/svelte';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';

const mocks = vi.hoisted(() => ({
    getProjectStackingPreviewQuery: vi.fn(),
    getProjectStackingQuery: vi.fn(),
    mutateAsync: vi.fn(),
    postProjectStackingTestMutation: vi.fn(),
    putProjectStackingMutation: vi.fn(),
    testAsync: vi.fn()
}));

vi.mock('#features/projects/api.svelte.ts', () => ({
    getProjectStackingPreviewQuery: mocks.getProjectStackingPreviewQuery,
    getProjectStackingQuery: mocks.getProjectStackingQuery,
    postProjectStackingTestMutation: mocks.postProjectStackingTestMutation,
    putProjectStackingMutation: mocks.putProjectStackingMutation
}));
vi.mock('svelte-sonner', () => ({ toast: { error: vi.fn(), success: vi.fn() } }));

import { toast } from 'svelte-sonner';

import ProjectStackingSettings from './project-stacking-settings.svelte';

const versions = [
    { description: 'The original algorithm.', name: 'Legacy', version: 1 },
    { description: 'Groups errors by where they happened.', name: 'Platform-aware', version: 2 }
];
const ruleSets = [
    {
        description: 'DbUpdateException wraps the database error.',
        id: 'dotnet/efcore',
        name: 'efcore',
        platform: 'dotnet',
        rules: [
            {
                comment: null,
                id: 'dotnet/efcore:unwrap-db-update',
                revision: '1a2b3c4d',
                text: 'type:Microsoft.EntityFrameworkCore.DbUpdateException -> unwrap'
            },
            {
                comment: 'Every save goes through the DbContext.',
                id: 'dotnet/efcore:save-changes',
                revision: '5e6f7a8b',
                text: 'function:*.SaveChanges -> library'
            }
        ],
        title: 'Entity Framework Core'
    },
    {
        description: 'The runtime and framework.',
        id: 'dotnet/base',
        name: 'base',
        platform: 'dotnet',
        rules: [{ comment: null, id: 'dotnet/base:framework', revision: '9c0d1e2f', text: 'namespace:System,Microsoft -> library' }],
        title: '.NET'
    }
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
    rule_hits: [],
    split_stacks: 1,
    splits: [{ new_stack_count: 2, stack: { id: '507f1f77bcf86cd799439013', title: 'Split C' } }],
    stacks_after: 8,
    stacks_before: 10,
    version: 2
};

function arrange(stacking: object) {
    mocks.getProjectStackingQuery.mockReturnValue({
        data: { disabled_rules: [], platforms: [], renamed_rules: {}, rule_sets: ruleSets, ...stacking },
        isError: false
    });
    mocks.postProjectStackingTestMutation.mockReturnValue({ isPending: false, mutateAsync: mocks.testAsync });
    mocks.getProjectStackingPreviewQuery.mockReturnValue({ data: preview, isError: false, isPending: false });
    mocks.putProjectStackingMutation.mockReturnValue({ isPending: false, mutateAsync: mocks.mutateAsync });
    mocks.mutateAsync.mockResolvedValue({});
    mocks.testAsync.mockResolvedValue({ ...preview, merged_stacks: 0, merges: [], split_stacks: 0, splits: [], stacks_after: 10 });
}

describe('ProjectStackingSettings', () => {
    afterEach(() => {
        cleanup();
        vi.resetAllMocks();
    });

    it('shows the current version and offers no other version when already on the latest', () => {
        // Arrange
        arrange({ latest_version: 2, version: 2, versions });

        // Act
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Assert
        expect(screen.getByText('Platform-aware')).toBeVisible();
        expect(screen.queryByRole('button', { name: 'Upgrade stacking' })).toBeNull();
        expect(screen.queryByRole('button', { name: /Switch to|Legacy/ })).toBeNull();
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

        expect(dialog).toHaveTextContent("You can't go back to an earlier version.");

        // Act
        await user.click(screen.getByRole('button', { name: 'Upgrade' }));

        // Assert
        await waitFor(() => expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ version: 2 }));
    });

    it('limits the examples to five merged groups', async () => {
        // Arrange
        const merges = Array.from({ length: 8 }, (_, i) => [{ id: `507f1f77bcf86cd79943901${i}`, title: `Group ${i}` }]);
        arrange({ latest_version: 2, version: 1, versions });
        mocks.getProjectStackingPreviewQuery.mockReturnValue({ data: { ...preview, merges }, isError: false, isPending: false });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Act
        await user.click(screen.getByRole('button', { name: 'Upgrade stacking' }));

        // Assert
        await screen.findByRole('dialog');
        expect(screen.getAllByRole('link', { name: /Group/ })).toHaveLength(5);
    });

    it('explains the notification hold after an upgrade', () => {
        // Arrange
        arrange({ latest_version: 2, notifications_held_until_utc: '2027-01-15T00:00:00Z', version: 2, version_changed_utc: '2027-01-14T00:00:00Z', versions });

        // Act
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Assert
        expect(screen.getByText(/new stacks don't send new error notifications/)).toBeVisible();
        expect(screen.queryByRole('button', { name: 'Upgrade stacking' })).toBeNull();
    });

    it('keeps save disabled until the rules change, then saves them', async () => {
        // Arrange
        arrange({ latest_version: 2, rules: 'path:**/legacy/** -> library', version: 2, versions });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        const save = screen.getByRole('button', { name: 'Save rules' });
        const textarea = screen.getByLabelText('Stacking Rules');

        // Assert
        expect(save).toBeDisabled();
        expect(textarea).toHaveValue('path:**/legacy/** -> library');
        expect(screen.queryByText(/Rules only apply to Platform-aware/)).toBeNull();

        // Act
        await user.clear(textarea);
        await user.type(textarea, 'type:*Http* -> split http');
        await user.click(save);

        // Assert
        await waitFor(() => expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ rules: 'type:*Http* -> split http' }));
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
        await user.click(screen.getByRole('button', { name: 'Add rule' }));
        await user.type(screen.getByLabelText('Stacking Rules'), 'bad');
        await user.click(screen.getByRole('button', { name: 'Save rules' }));

        // Assert
        expect(await screen.findByText('Line 2: unknown matcher "foo".')).toBeVisible();
        expect(screen.getByText('Line 5: missing action.')).toBeVisible();
        expect(toast.error).not.toHaveBeenCalled();
    });

    it.each(['Test rules', 'Save rules'])('moves focus to the rules when %s finds a rule error', async (button) => {
        // Arrange
        arrange({ latest_version: 2, rules: 'bad', version: 2, versions });
        mocks.testAsync.mockRejectedValue({ errors: { rules: ['Line 1: missing action.'] }, status: 422 });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await user.type(screen.getByLabelText('Stacking Rules'), 'x');

        // Act
        await user.click(screen.getByRole('button', { name: button }));

        // Assert
        expect(await screen.findByText('Line 1: missing action.')).toBeVisible();
        await waitFor(() => expect(screen.getByLabelText('Stacking Rules')).toHaveFocus());
        expect(screen.queryByRole('alertdialog')).toBeNull();
        expect(mocks.mutateAsync).not.toHaveBeenCalled();
    });

    it('closes the confirmation and moves focus to the rules when saving finds a rule error', async () => {
        // Arrange
        arrange({ latest_version: 2, rules: 'bad', version: 2, versions });
        mocks.testAsync.mockResolvedValue(preview);
        mocks.mutateAsync.mockRejectedValue({ errors: { rules: ['Line 1: missing action.'] }, status: 422 });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await user.type(screen.getByLabelText('Stacking Rules'), 'x');
        await user.click(screen.getByRole('button', { name: 'Save rules' }));

        // Act
        await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Save' }));

        // Assert
        await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
        await waitFor(() => expect(screen.getByLabelText('Stacking Rules')).toHaveFocus());
        expect(screen.getByText('Line 1: missing action.')).toBeVisible();
        expect(screen.getByLabelText('Stacking Rules')).toHaveValue('badx');
    });

    it('says the rules were removed when saving an empty draft', async () => {
        // Arrange
        arrange({ latest_version: 2, rules: 'type:X -> unwrap', version: 2, versions });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await user.clear(screen.getByLabelText('Stacking Rules'));

        // Act
        await user.click(screen.getByRole('button', { name: 'Save rules' }));

        // Assert
        await waitFor(() => expect(toast.success).toHaveBeenCalledExactlyOnceWith('Stacking rules removed.'));
        expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ rules: '' });
    });

    it('keeps what is typed while a save is running', async () => {
        // Arrange
        let finishSave: (value: object) => void = () => {};
        arrange({ latest_version: 2, rules: 'type:X -> unwrap', version: 2, versions });
        mocks.mutateAsync.mockReturnValue(new Promise((resolve) => (finishSave = resolve)));
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        const textarea = screen.getByLabelText('Stacking Rules');
        await user.type(textarea, ' ');
        await user.click(screen.getByRole('button', { name: 'Save rules' }));
        await waitFor(() => expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ rules: 'type:X -> unwrap ' }));

        // Act
        await user.type(textarea, '# more');
        finishSave({});

        // Assert
        await waitFor(() => expect(toast.success).toHaveBeenCalled());
        expect(textarea).toHaveValue('type:X -> unwrap # more');
    });

    it('turns a built-in rule set off and saves only the disabled rules', async () => {
        // Arrange
        arrange({ latest_version: 2, version: 2, versions });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await user.click(screen.getByRole('button', { name: 'Show built-in rules' }));
        await user.click(screen.getByRole('button', { name: /\.NET/ }));

        // Act
        await user.click(screen.getByRole('switch', { name: 'Use the Entity Framework Core rules' }));
        await user.click(screen.getByRole('button', { name: 'Save rules' }));

        // Assert
        await waitFor(() => expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ disabled_rules: ['dotnet/efcore'] }));
    });

    it('hides the built-in rules behind a summary of the platforms the project sends', async () => {
        // Arrange
        arrange({ disabled_rules: ['dotnet/efcore'], latest_version: 2, platforms: ['dotnet', 'go'], version: 2, versions });
        const user = userEvent.setup();

        // Act
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Assert
        expect(screen.getByText('Using 3 built-in rules for .NET.')).toBeVisible();
        expect(screen.getByText('1 turned off')).toBeVisible();
        expect(screen.queryByRole('button', { name: /\.NET/ })).toBeNull();

        // Act
        await user.click(screen.getByRole('button', { name: 'Show built-in rules' }));

        // Assert
        expect(screen.getByRole('button', { name: /\.NET/ })).toBeVisible();
    });

    async function openEfCoreRules(user: ReturnType<typeof userEvent.setup>) {
        await user.click(screen.getByRole('button', { name: 'Show built-in rules' }));
        await user.click(screen.getByRole('button', { name: /\.NET/ }));
        await user.click(screen.getAllByRole('button', { name: '2 rules' })[0]!);
    }

    it('adds a rule like a built-in one, with its comment and no overrides line', async () => {
        // Arrange
        arrange({ latest_version: 2, rules: 'path:**/legacy/** -> library', version: 2, versions });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await openEfCoreRules(user);

        // Act
        await user.click(screen.getByRole('button', { name: 'Add a rule like this: function:*.SaveChanges -> library' }));

        // Assert
        expect(screen.getByLabelText('Stacking Rules')).toHaveValue(
            'path:**/legacy/** -> library\n\n# Every save goes through the DbContext.\nfunction:*.SaveChanges -> library'
        );
        expect(screen.getByRole('switch', { name: 'Use rule: function:*.SaveChanges -> library' })).toBeChecked();
        expect(screen.getByRole('button', { name: 'Add a rule like this: function:*.SaveChanges -> library' })).toBeVisible();
    });

    it('adds a rule like a built-in one when the project has no rules, revealing the textarea', async () => {
        // Arrange
        arrange({ latest_version: 2, version: 2, versions });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await openEfCoreRules(user);
        expect(screen.queryByLabelText('Stacking Rules')).toBeNull();

        // Act
        await user.click(screen.getByRole('button', { name: 'Add a rule like this: type:Microsoft.EntityFrameworkCore.DbUpdateException -> unwrap' }));

        // Assert
        expect(screen.getByLabelText('Stacking Rules')).toHaveValue('type:Microsoft.EntityFrameworkCore.DbUpdateException -> unwrap');
        expect(screen.getByLabelText('Stacking Rules')).toHaveFocus();
    });

    it('replaces a built-in rule with a linked copy that records the revision', async () => {
        // Arrange
        arrange({ latest_version: 2, rules: 'path:**/legacy/** -> library', version: 2, versions });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await openEfCoreRules(user);

        // Act
        await user.click(screen.getByRole('button', { name: 'Replace rule: function:*.SaveChanges -> library' }));

        // Assert
        expect(screen.getByLabelText('Stacking Rules')).toHaveValue(
            'path:**/legacy/** -> library\n\n# overrides dotnet/efcore:save-changes@5e6f7a8b\nfunction:*.SaveChanges -> library'
        );
        expect(screen.getByRole('switch', { name: 'Use rule: function:*.SaveChanges -> library' })).not.toBeChecked();
        expect(screen.getByRole('switch', { name: 'Use rule: function:*.SaveChanges -> library' })).toBeDisabled();
        expect(screen.getByText('Replaced')).toBeVisible();
        expect(screen.queryByRole('button', { name: 'Replace rule: function:*.SaveChanges -> library' })).toBeNull();

        // Act
        await user.click(screen.getByRole('button', { name: 'Save rules' }));

        // Assert
        await waitFor(() =>
            expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({
                rules: 'path:**/legacy/** -> library\n\n# overrides dotnet/efcore:save-changes@5e6f7a8b\nfunction:*.SaveChanges -> library'
            })
        );
    });

    it('collapses the empty rules textarea into a prompt until a rule is added', async () => {
        // Arrange
        arrange({ latest_version: 2, version: 2, versions });
        const user = userEvent.setup();

        // Act
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Assert
        expect(screen.getByText('No rules of your own yet.')).toBeVisible();
        expect(screen.queryByLabelText('Stacking Rules')).toBeNull();

        // Act
        await user.click(screen.getByRole('button', { name: 'Add rule' }));

        // Assert
        expect(screen.getByLabelText('Stacking Rules')).toHaveFocus();
        expect(screen.queryByText('No rules of your own yet.')).toBeNull();
    });

    it('shows an unsaved changes bar after turning a rule off, and discards the draft', async () => {
        // Arrange
        arrange({ latest_version: 2, version: 2, versions });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        expect(screen.queryByText('You have unsaved stacking changes')).toBeNull();
        await user.click(screen.getByRole('button', { name: 'Show built-in rules' }));
        await user.click(screen.getByRole('button', { name: /\.NET/ }));

        // Act
        await user.click(screen.getByRole('switch', { name: 'Use the Entity Framework Core rules' }));

        // Assert
        expect(screen.getByText('You have unsaved stacking changes')).toBeVisible();

        // Act
        await user.click(screen.getByRole('button', { name: 'Discard' }));

        // Assert
        expect(screen.queryByText('You have unsaved stacking changes')).toBeNull();
        expect(screen.getByRole('switch', { name: 'Use the Entity Framework Core rules' })).toBeChecked();
    });

    it('turns off a single rule as id@revision', async () => {
        // Arrange
        arrange({ latest_version: 2, version: 2, versions });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await openEfCoreRules(user);

        // Act
        await user.click(screen.getByRole('switch', { name: 'Use rule: function:*.SaveChanges -> library' }));
        await user.click(screen.getByRole('button', { name: 'Save' }));

        // Assert
        await waitFor(() => expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ disabled_rules: ['dotnet/efcore:save-changes@5e6f7a8b'] }));
    });

    it('tests the changes before saving, and confirms when recent errors would stack differently', async () => {
        // Arrange
        arrange({ latest_version: 2, rules: 'path:**/legacy/** -> library', version: 2, versions });
        mocks.testAsync.mockResolvedValue(preview);
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await user.type(screen.getByLabelText('Stacking Rules'), 'x');

        // Act
        await user.click(screen.getByRole('button', { name: 'Save rules' }));

        // Assert
        const dialog = await screen.findByRole('alertdialog');
        expect(mocks.testAsync).toHaveBeenCalledExactlyOnceWith({ disabled_rules: [], rules: 'path:**/legacy/** -> libraryx' });
        expect(dialog).toHaveTextContent('3 merged, 1 split');
        expect(mocks.mutateAsync).not.toHaveBeenCalled();

        // Act
        await user.click(within(dialog).getByRole('button', { name: 'Save' }));

        // Assert
        await waitFor(() => expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ rules: 'path:**/legacy/** -> libraryx' }));
        await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    });

    it('does not save when the confirmation is cancelled', async () => {
        // Arrange
        arrange({ latest_version: 2, version: 2, versions });
        mocks.testAsync.mockResolvedValue(preview);
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await user.click(screen.getByRole('button', { name: 'Add rule' }));
        await user.type(screen.getByLabelText('Stacking Rules'), 'type:X -> unwrap');

        // Act
        await user.click(screen.getByRole('button', { name: 'Save rules' }));
        await screen.findByRole('alertdialog');
        await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Cancel' }));

        // Assert
        expect(mocks.mutateAsync).not.toHaveBeenCalled();
    });

    it('still lets the changes be saved when the test fails', async () => {
        // Arrange
        arrange({ latest_version: 2, version: 2, versions });
        mocks.testAsync.mockRejectedValue(new Error('boom'));
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await user.click(screen.getByRole('button', { name: 'Add rule' }));
        await user.type(screen.getByLabelText('Stacking Rules'), 'type:X -> unwrap');

        // Act
        await user.click(screen.getByRole('button', { name: 'Save rules' }));

        // Assert
        const dialog = await screen.findByRole('alertdialog');
        expect(dialog).toHaveTextContent("We couldn't test these changes");

        // Act
        await user.click(within(dialog).getByRole('button', { name: 'Save' }));

        // Assert
        await waitFor(() => expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ rules: 'type:X -> unwrap' }));
    });

    it('flags built-in rules that changed since they were turned off or replaced, and keeps them on request', async () => {
        // Arrange
        arrange({
            disabled_rules: ['dotnet/efcore:unwrap-db-update@0ld0ld00'],
            latest_version: 2,
            renamed_rules: { 'dotnet/base:old-name': 'dotnet/base:framework' },
            rules: '# overrides dotnet/base:old-name@0ld0ld01\nnamespace:System -> library',
            version: 2,
            versions
        });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await openEfCoreRules(user);

        // Assert
        expect(screen.getByText('type:Microsoft.EntityFrameworkCore.DbUpdateException -> unwrap changed since you turned it off.')).toBeVisible();
        expect(screen.getByText('namespace:System,Microsoft -> library changed since you replaced it.')).toBeVisible();
        expect(screen.getByRole('switch', { name: 'Use rule: type:Microsoft.EntityFrameworkCore.DbUpdateException -> unwrap' })).not.toBeChecked();

        // Act
        await user.click(screen.getByRole('button', { name: 'Keep it off' }));
        await user.click(screen.getByRole('button', { name: 'Keep my replacement' }));

        // Assert
        expect(screen.queryByRole('button', { name: 'Keep it off' })).toBeNull();
        expect(screen.getByRole('switch', { name: 'Use rule: type:Microsoft.EntityFrameworkCore.DbUpdateException -> unwrap' })).not.toBeChecked();

        // Act
        await user.click(screen.getByRole('button', { name: 'Save rules' }));

        // Assert
        await waitFor(() =>
            expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({
                disabled_rules: ['dotnet/efcore:unwrap-db-update@1a2b3c4d'],
                rules: '# overrides dotnet/base:framework@9c0d1e2f\nnamespace:System -> library'
            })
        );
    });

    it('does not flag a rule turned off by a bare id or the current revision', async () => {
        // Arrange
        arrange({
            disabled_rules: ['dotnet/efcore:unwrap-db-update@1a2b3c4d', 'dotnet/efcore:save-changes'],
            latest_version: 2,
            version: 2,
            versions
        });

        // Act
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Assert
        expect(screen.queryByRole('button', { name: /Keep it off|Dismiss/ })).toBeNull();
        expect(screen.getByText('2 turned off')).toBeVisible();
    });

    it('tests the draft rules and shows what each of them matched', async () => {
        // Arrange
        arrange({ latest_version: 2, rules: '# mine\ntype:TimeoutException -> group timeouts\npath:**/old/** -> library', version: 2, versions });
        mocks.testAsync.mockResolvedValue({
            ...preview,
            rule_hits: [
                { events: 12, id: 'custom:2' },
                { events: 40, id: 'dotnet/efcore:unwrap-db-update' }
            ]
        });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Act
        await user.click(screen.getByRole('button', { name: 'Test rules' }));

        // Assert
        const results = await screen.findByText('Test results');
        const panel = results.closest('[data-slot="stacking-test-results"]') as HTMLElement;
        expect(mocks.testAsync).toHaveBeenCalledExactlyOnceWith({
            disabled_rules: [],
            rules: '# mine\ntype:TimeoutException -> group timeouts\npath:**/old/** -> library'
        });
        expect(panel).toHaveTextContent('Stacks: 10 to 8');
        expect(panel).toHaveTextContent('type:TimeoutException -> group timeouts 12 matched');
        expect(panel).toHaveTextContent('path:**/old/** -> library No matches');
        expect(mocks.mutateAsync).not.toHaveBeenCalled();

        // Act
        await user.type(screen.getByLabelText('Stacking Rules'), 'x');

        // Assert
        expect(panel).toHaveTextContent('Your rules changed since this test.');
    });

    it('shows the rules an upgrade converts from the legacy settings', async () => {
        // Arrange
        arrange({ latest_version: 2, upgrade_rules: 'function:Assert,WriteLine -> library', version: 1, versions });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Act
        await user.click(screen.getByRole('button', { name: 'Upgrade stacking' }));

        // Assert
        const dialog = await screen.findByRole('dialog');
        expect(dialog).toHaveTextContent('Your Common Methods setting becomes these stacking rules');
        expect(dialog).toHaveTextContent('function:Assert,WriteLine -> library');
        expect(dialog).toHaveTextContent('Your User Namespaces setting, if you set one, keeps applying.');
        expect(dialog).toHaveTextContent('The preview covers errors only.');
    });

    it('blocks the upgrade while there are unsaved changes, which it would conflict with', async () => {
        // Arrange
        arrange({ latest_version: 2, rules: 'type:X -> unwrap', version: 1, versions });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Act
        await user.type(screen.getByLabelText('Stacking Rules'), 'x');

        // Assert
        expect(screen.getByRole('button', { name: 'Upgrade stacking' })).toBeDisabled();
        expect(screen.getByText('Save or discard your changes to upgrade.')).toBeVisible();

        // Act
        await user.click(screen.getByRole('button', { name: 'Discard' }));

        // Assert
        expect(screen.getByRole('button', { name: 'Upgrade stacking' })).toBeEnabled();
    });

    it('says so when there are no recent errors to preview an upgrade with', async () => {
        // Arrange
        arrange({ latest_version: 2, version: 1, versions });
        mocks.getProjectStackingPreviewQuery.mockReturnValue({ data: { ...preview, events_sampled: 0 }, isError: false, isPending: false });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Act
        await user.click(screen.getByRole('button', { name: 'Upgrade stacking' }));

        // Assert
        const dialog = await screen.findByRole('dialog');
        expect(dialog).toHaveTextContent('This project has no recent errors to preview.');
        expect(dialog).not.toHaveTextContent('Sampled');
    });
});
