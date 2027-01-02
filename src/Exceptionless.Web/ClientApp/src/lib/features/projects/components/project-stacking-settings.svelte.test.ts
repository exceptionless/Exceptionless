import { cleanup, render, screen, waitFor, within } from '@testing-library/svelte';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';

const mocks = vi.hoisted(() => ({
    beforeNavigate: vi.fn(),
    getProjectStackingQuery: vi.fn(),
    goto: vi.fn(),
    mutateAsync: vi.fn(),
    postProjectStackingTestMutation: vi.fn(),
    putProjectStackingMutation: vi.fn(),
    testAsync: vi.fn()
}));

vi.mock('$app/navigation', () => ({ beforeNavigate: mocks.beforeNavigate, goto: mocks.goto }));
vi.mock('#features/projects/api.svelte.ts', () => ({
    getProjectStackingQuery: mocks.getProjectStackingQuery,
    postProjectStackingTestMutation: mocks.postProjectStackingTestMutation,
    putProjectStackingMutation: mocks.putProjectStackingMutation
}));
vi.mock('svelte-sonner', () => ({ toast: { error: vi.fn(), success: vi.fn() } }));

import { toast } from 'svelte-sonner';

import ProjectStackingSettings from './project-stacking-settings.svelte';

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
                text: 'type:Microsoft.EntityFrameworkCore.DbUpdateException -> unwrap'
            },
            {
                comment: 'Every save goes through the DbContext.',
                id: 'dotnet/efcore:save-changes',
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
        rules: [{ comment: null, id: 'dotnet/base:framework', text: 'namespace:System,Microsoft -> library' }],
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
    stacks_before: 10
};

function arrange(stacking: object) {
    mocks.getProjectStackingQuery.mockReturnValue({
        data: { disabled_rules: [], platforms: [], rule_sets: ruleSets, ...stacking },
        isError: false
    });
    mocks.postProjectStackingTestMutation.mockReturnValue({ isPending: false, mutateAsync: mocks.testAsync });
    mocks.putProjectStackingMutation.mockReturnValue({ isPending: false, mutateAsync: mocks.mutateAsync });
    mocks.mutateAsync.mockResolvedValue({});
    mocks.testAsync.mockResolvedValue({ ...preview, merged_stacks: 0, merges: [], split_stacks: 0, splits: [], stacks_after: 10 });
}

describe('ProjectStackingSettings', () => {
    afterEach(() => {
        cleanup();
        vi.resetAllMocks();
    });

    it('shows the saved rules with nothing to save until they change', () => {
        // Arrange
        arrange({ rules: 'path:**/legacy/** -> library' });

        // Act
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Assert
        expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
        expect(screen.getByLabelText('Your Rules')).toHaveValue('path:**/legacy/** -> library');
        expect(screen.queryByText('You have unsaved stacking changes')).toBeNull();
    });

    it('saves the changed rules', async () => {
        // Arrange
        arrange({ rules: 'path:**/legacy/** -> library' });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        const textarea = screen.getByLabelText('Your Rules');

        // Act
        await user.clear(textarea);
        await user.type(textarea, 'type:*Http* -> split http');
        await user.click(screen.getByRole('button', { name: 'Save' }));

        // Assert
        await waitFor(() => expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ rules: 'type:*Http* -> split http' }));
        expect(toast.success).toHaveBeenCalled();
    });

    it('shows each rule error from a 422 under the textarea', async () => {
        // Arrange
        arrange({});
        mocks.mutateAsync.mockRejectedValue({
            errors: { rules: ['Line 2: unknown matcher "foo".', 'Line 5: missing action.'] },
            status: 422
        });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Act
        await openCustomize(user);
        await user.click(screen.getByRole('button', { name: 'Add rule' }));
        await user.type(screen.getByLabelText('Your Rules'), 'bad');
        await user.click(screen.getByRole('button', { name: 'Save' }));

        // Assert
        expect(await screen.findByText('Line 2: unknown matcher "foo".')).toBeVisible();
        expect(screen.getByText('Line 5: missing action.')).toBeVisible();
        expect(toast.error).not.toHaveBeenCalled();
    });

    it.each(['Test on recent errors', 'Save'])('moves focus to the rules when %s finds a rule error', async (button) => {
        // Arrange
        arrange({ rules: 'bad' });
        mocks.testAsync.mockRejectedValue({ errors: { rules: ['Line 1: missing action.'] }, status: 422 });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await user.type(screen.getByLabelText('Your Rules'), 'x');

        // Act
        await user.click(screen.getByRole('button', { name: button }));

        // Assert
        expect(await screen.findByText('Line 1: missing action.')).toBeVisible();
        await waitFor(() => expect(screen.getByLabelText('Your Rules')).toHaveFocus());
        expect(screen.queryByRole('alertdialog')).toBeNull();
        expect(mocks.mutateAsync).not.toHaveBeenCalled();
    });

    it('closes the confirmation and moves focus to the rules when saving finds a rule error', async () => {
        // Arrange
        arrange({ rules: 'bad' });
        mocks.testAsync.mockResolvedValue(preview);
        mocks.mutateAsync.mockRejectedValue({ errors: { rules: ['Line 1: missing action.'] }, status: 422 });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await user.type(screen.getByLabelText('Your Rules'), 'x');
        await user.click(screen.getByRole('button', { name: 'Save' }));

        // Act
        await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Save' }));

        // Assert
        await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
        await waitFor(() => expect(screen.getByLabelText('Your Rules')).toHaveFocus());
        expect(screen.getByText('Line 1: missing action.')).toBeVisible();
        expect(screen.getByLabelText('Your Rules')).toHaveValue('badx');
    });

    it('says the rules were removed when saving an empty draft', async () => {
        // Arrange
        arrange({ rules: 'type:X -> unwrap' });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await user.clear(screen.getByLabelText('Your Rules'));

        // Act
        await user.click(screen.getByRole('button', { name: 'Save' }));

        // Assert
        await waitFor(() => expect(toast.success).toHaveBeenCalledExactlyOnceWith('Stacking rules removed.'));
        expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ rules: '' });
    });

    it('keeps what is typed while a save is running', async () => {
        // Arrange
        let finishSave: (value: object) => void = () => {};
        arrange({ rules: 'type:X -> unwrap' });
        mocks.mutateAsync.mockReturnValue(new Promise((resolve) => (finishSave = resolve)));
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        const textarea = screen.getByLabelText('Your Rules');
        await user.type(textarea, ' ');
        await user.click(screen.getByRole('button', { name: 'Save' }));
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
        arrange({});
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await openCustomize(user);
        await user.click(screen.getByRole('button', { name: /\.NET/ }));

        // Act
        await user.click(screen.getByRole('switch', { name: 'Use the Entity Framework Core rules' }));
        await user.click(screen.getByRole('button', { name: 'Save' }));

        // Assert
        await waitFor(() => expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ disabled_rules: ['dotnet/efcore'] }));
    });

    it('says stacking is automatic and keeps the rules closed until the project has its own', () => {
        // Arrange
        arrange({ platforms: ['dotnet', 'go'] });

        // Act
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Assert
        expect(screen.getByText(/grouped into one stack automatically/)).toBeVisible();
        expect(screen.getByRole('button', { name: /^Stacking Rules 3 built-in rules for \.NET$/ })).toHaveAttribute('aria-expanded', 'false');
        expect(screen.getByText('Built-in Rules')).not.toBeVisible();
    });

    it('opens and sums up the rules when the project customized them', () => {
        // Arrange
        arrange({ disabled_rules: ['dotnet/efcore'], rules: '# mine\ntype:X -> unwrap' });

        // Act
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Assert
        expect(screen.getByRole('button', { name: /^Stacking Rules 1 rule of your own, 1 built-in turned off$/ })).toHaveAttribute('aria-expanded', 'true');
        expect(screen.getByLabelText('Your Rules')).toHaveValue('# mine\ntype:X -> unwrap');
    });

    it('tells rules that were added for the project from its own, and stays closed for them', () => {
        // Arrange
        const added =
            '# Added for messages that only differ in a value, so new ones like them go to the same stack.\nmessage:"User * signed in" -> group user-signed-in';
        arrange({ rules: added });

        // Act
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Assert
        expect(screen.getByRole('button', { name: /^Stacking Rules 1 added for you$/ })).toHaveAttribute('aria-expanded', 'false');
    });

    async function openCustomize(user: ReturnType<typeof userEvent.setup>) {
        const trigger = screen.getByRole('button', { name: /^Stacking Rules/ });
        if (trigger.getAttribute('aria-expanded') !== 'true') {
            await user.click(trigger);
        }
    }

    async function openEfCoreRules(user: ReturnType<typeof userEvent.setup>) {
        await openCustomize(user);
        await user.click(screen.getByRole('button', { name: /\.NET/ }));
        await user.click(screen.getAllByRole('button', { name: '2 rules' })[0]!);
    }

    it('adds a rule like a built-in one, with its comment', async () => {
        // Arrange
        arrange({ rules: 'path:**/legacy/** -> library' });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await openEfCoreRules(user);

        // Act
        await user.click(screen.getByRole('button', { name: 'Add a rule like this: function:*.SaveChanges -> library' }));

        // Assert
        expect(screen.getByLabelText('Your Rules')).toHaveValue(
            'path:**/legacy/** -> library\n\n# Every save goes through the DbContext.\nfunction:*.SaveChanges -> library'
        );
        expect(screen.getByRole('switch', { name: 'Use rule: function:*.SaveChanges -> library' })).toBeChecked();
        expect(screen.getByRole('button', { name: 'Add a rule like this: function:*.SaveChanges -> library' })).toBeVisible();
    });

    it('adds a rule like a built-in one when the project has no rules, revealing the textarea', async () => {
        // Arrange
        arrange({});
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await openEfCoreRules(user);
        const textareaBefore = screen.queryByLabelText('Your Rules');

        // Act
        await user.click(screen.getByRole('button', { name: 'Add a rule like this: type:Microsoft.EntityFrameworkCore.DbUpdateException -> unwrap' }));

        // Assert
        expect(textareaBefore).toBeNull();
        expect(screen.getByLabelText('Your Rules')).toHaveValue('type:Microsoft.EntityFrameworkCore.DbUpdateException -> unwrap');
        expect(screen.getByLabelText('Your Rules')).toHaveFocus();
    });

    it('shows a prompt instead of an empty rules textarea', async () => {
        // Arrange
        arrange({});
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Act
        await openCustomize(user);

        // Assert
        expect(screen.getByText('No rules of your own yet.')).toBeVisible();
        expect(screen.queryByLabelText('Your Rules')).toBeNull();
    });

    it('replaces the empty rules prompt with a focused textarea when a rule is added', async () => {
        // Arrange
        arrange({});
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Act
        await openCustomize(user);
        await user.click(screen.getByRole('button', { name: 'Add rule' }));

        // Assert
        expect(screen.getByLabelText('Your Rules')).toHaveFocus();
        expect(screen.queryByText('No rules of your own yet.')).toBeNull();
    });

    it('shows an unsaved changes bar after turning a rule off', async () => {
        // Arrange
        arrange({});
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await openCustomize(user);
        await user.click(screen.getByRole('button', { name: /\.NET/ }));

        // Act
        await user.click(screen.getByRole('switch', { name: 'Use the Entity Framework Core rules' }));

        // Assert
        expect(screen.getByText('You have unsaved stacking changes')).toBeVisible();
    });

    it('discards the draft', async () => {
        // Arrange
        arrange({});
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await openCustomize(user);
        await user.click(screen.getByRole('button', { name: /\.NET/ }));
        await user.click(screen.getByRole('switch', { name: 'Use the Entity Framework Core rules' }));

        // Act
        await user.click(screen.getByRole('button', { name: 'Discard' }));

        // Assert
        expect(screen.queryByText('You have unsaved stacking changes')).toBeNull();
        expect(screen.getByRole('switch', { name: 'Use the Entity Framework Core rules' })).toBeChecked();
    });

    it('asks before leaving with unsaved changes', async () => {
        // Arrange
        arrange({ rules: 'type:X -> unwrap' });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        const navigation = { cancel: vi.fn(), to: { url: new URL('https://localhost/stack/all') }, willUnload: false };
        const navigate = mocks.beforeNavigate.mock.calls[0]![0] as (navigation: unknown) => void;
        navigate(navigation);
        const cancelsBeforeChange = navigation.cancel.mock.calls.length;

        // Act
        await user.type(screen.getByLabelText('Your Rules'), 'x');
        navigate(navigation);
        await user.click(await screen.findByRole('button', { name: 'Discard and Leave' }));

        // Assert
        expect(cancelsBeforeChange).toBe(0);
        expect(navigation.cancel).toHaveBeenCalledOnce();
        await waitFor(() => expect(mocks.goto).toHaveBeenCalledExactlyOnceWith(navigation.to.url));
        expect(screen.queryByText('You have unsaved stacking changes')).toBeNull();
    });

    it('disables discard while the changes are being tested', async () => {
        // Arrange
        arrange({ rules: 'type:X -> unwrap' });
        mocks.postProjectStackingTestMutation.mockReturnValue({ isPending: true, mutateAsync: mocks.testAsync });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });

        // Act
        await user.type(screen.getByLabelText('Your Rules'), 'x');

        // Assert
        expect(screen.getByText('You have unsaved stacking changes')).toBeVisible();
        expect(screen.getByRole('button', { name: 'Discard' })).toBeDisabled();
    });

    it('turns off a single rule', async () => {
        // Arrange
        arrange({});
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await openEfCoreRules(user);

        // Act
        await user.click(screen.getByRole('switch', { name: 'Use rule: function:*.SaveChanges -> library' }));
        await user.click(screen.getByRole('button', { name: 'Save' }));

        // Assert
        await waitFor(() => expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ disabled_rules: ['dotnet/efcore:save-changes'] }));
    });

    it('tests the changes before saving, and asks when recent errors would stack differently', async () => {
        // Arrange
        arrange({ rules: 'path:**/legacy/** -> library' });
        mocks.testAsync.mockResolvedValue(preview);
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await user.type(screen.getByLabelText('Your Rules'), 'x');

        // Act
        await user.click(screen.getByRole('button', { name: 'Save' }));

        // Assert
        const dialog = await screen.findByRole('alertdialog');
        expect(mocks.testAsync).toHaveBeenCalledExactlyOnceWith({ disabled_rules: [], rules: 'path:**/legacy/** -> libraryx' });
        expect(dialog).toHaveTextContent('3 merged, 1 split');
        expect(mocks.mutateAsync).not.toHaveBeenCalled();
    });

    it('saves the tested changes and closes the confirmation when it is accepted', async () => {
        // Arrange
        arrange({ rules: 'path:**/legacy/** -> library' });
        mocks.testAsync.mockResolvedValue(preview);
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await user.type(screen.getByLabelText('Your Rules'), 'x');
        await user.click(screen.getByRole('button', { name: 'Save' }));
        const dialog = await screen.findByRole('alertdialog');

        // Act
        await user.click(within(dialog).getByRole('button', { name: 'Save' }));

        // Assert
        await waitFor(() => expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ rules: 'path:**/legacy/** -> libraryx' }));
        await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    });

    it('limits each merged group in the confirmation to five stacks and counts the rest', async () => {
        // Arrange
        const group = Array.from({ length: 7 }, (_, i) => ({ id: `507f1f77bcf86cd79943901${i}`, title: `Stack ${i + 1}` }));
        arrange({ rules: 'type:X -> unwrap' });
        mocks.testAsync.mockResolvedValue({ ...preview, merges: [group] });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await user.type(screen.getByLabelText('Your Rules'), 'x');

        // Act
        await user.click(screen.getByRole('button', { name: 'Save' }));

        // Assert
        const dialog = await screen.findByRole('alertdialog');
        expect(within(dialog).getAllByRole('link', { name: /^Stack \d$/ })).toHaveLength(5);
        expect(dialog).toHaveTextContent('Stack 5 and 2 more');
    });

    it('does not save when the confirmation is cancelled', async () => {
        // Arrange
        arrange({});
        mocks.testAsync.mockResolvedValue(preview);
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await openCustomize(user);
        await user.click(screen.getByRole('button', { name: 'Add rule' }));
        await user.type(screen.getByLabelText('Your Rules'), 'type:X -> unwrap');
        await user.click(screen.getByRole('button', { name: 'Save' }));
        const dialog = await screen.findByRole('alertdialog');

        // Act
        await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));

        // Assert
        expect(mocks.mutateAsync).not.toHaveBeenCalled();
    });

    it('says so when the changes could not be tested', async () => {
        // Arrange
        arrange({});
        mocks.testAsync.mockRejectedValue(new Error('boom'));
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await openCustomize(user);
        await user.click(screen.getByRole('button', { name: 'Add rule' }));
        await user.type(screen.getByLabelText('Your Rules'), 'type:X -> unwrap');

        // Act
        await user.click(screen.getByRole('button', { name: 'Save' }));

        // Assert
        const dialog = await screen.findByRole('alertdialog');
        expect(dialog).toHaveTextContent("We couldn't test these changes");
    });

    it('still lets the changes be saved when the test fails', async () => {
        // Arrange
        arrange({});
        mocks.testAsync.mockRejectedValue(new Error('boom'));
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await openCustomize(user);
        await user.click(screen.getByRole('button', { name: 'Add rule' }));
        await user.type(screen.getByLabelText('Your Rules'), 'type:X -> unwrap');
        await user.click(screen.getByRole('button', { name: 'Save' }));
        const dialog = await screen.findByRole('alertdialog');

        // Act
        await user.click(within(dialog).getByRole('button', { name: 'Save' }));

        // Assert
        await waitFor(() => expect(mocks.mutateAsync).toHaveBeenCalledExactlyOnceWith({ rules: 'type:X -> unwrap' }));
    });

    it('tests the draft rules and shows what each of them matched', async () => {
        // Arrange
        arrange({ rules: '# mine\ntype:TimeoutException -> group timeouts\npath:**/old/** -> library\nsource:Acme.Auth message:"User *" -> group users' });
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
        await user.click(screen.getByRole('button', { name: 'Test on recent errors' }));

        // Assert
        const results = await screen.findByText('Test results');
        const panel = results.closest('[data-slot="stacking-test-results"]') as HTMLElement;
        expect(mocks.testAsync).toHaveBeenCalledExactlyOnceWith({
            disabled_rules: [],
            rules: '# mine\ntype:TimeoutException -> group timeouts\npath:**/old/** -> library\nsource:Acme.Auth message:"User *" -> group users'
        });
        expect(panel).toHaveTextContent('in 8 stacks instead of 10');
        expect(panel).toHaveTextContent('type:TimeoutException -> group timeouts 12 matched');
        expect(panel).toHaveTextContent('path:**/old/** -> library No errors');
        expect(panel).not.toHaveTextContent('-> group users');
        expect(panel).toHaveTextContent("Your rules also apply to log messages, which aren't counted here.");
        expect(mocks.mutateAsync).not.toHaveBeenCalled();
    });

    it('says when the rules changed since they were tested', async () => {
        // Arrange
        arrange({ rules: 'type:X -> unwrap' });
        const user = userEvent.setup();
        render(ProjectStackingSettings, { projectId: 'project-id' });
        await user.click(screen.getByRole('button', { name: 'Test on recent errors' }));
        const results = await screen.findByText('Test results');
        const panel = results.closest('[data-slot="stacking-test-results"]') as HTMLElement;

        // Act
        await user.type(screen.getByLabelText('Your Rules'), 'x');

        // Assert
        expect(panel).toHaveTextContent('Your rules changed since this test.');
    });
});
