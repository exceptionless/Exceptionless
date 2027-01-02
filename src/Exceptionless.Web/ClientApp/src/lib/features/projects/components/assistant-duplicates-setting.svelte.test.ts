import { ProblemDetails } from '@foundatiofx/fetchclient';
import { render, screen, waitFor } from '@testing-library/svelte';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';

const mocks = vi.hoisted(() => ({
    access: { enabled: true, has_access: true, upgrade_required: false } as {
        enabled: boolean;
        has_access: boolean;
        message?: string;
        upgrade_required: boolean;
    },
    isOn: false,
    mutateAsync: vi.fn()
}));

vi.mock('#features/assistant/api.svelte.ts', () => ({ getAssistantAccessQuery: () => ({ data: mocks.access }) }));
vi.mock('#features/projects/api.svelte.ts', () => ({
    getProjectStackingQuery: () => ({ data: { assistant_duplicates_enabled: mocks.isOn } }),
    putProjectStackingMutation: () => ({ isPending: false, mutateAsync: mocks.mutateAsync })
}));
vi.mock('svelte-sonner', () => ({ toast: { error: vi.fn(), success: vi.fn() } }));

import { toast } from 'svelte-sonner';

import { upgradeRequiredDialog } from '#features/billing/upgrade-required.svelte.ts';

import AssistantDuplicatesSetting from './assistant-duplicates-setting.svelte';

const noPlan = { enabled: true, has_access: false, message: 'Exie is available on Medium plans and higher.', upgrade_required: true };
const props = { organizationId: 'organization-id', projectId: 'project-id' };

describe('AssistantDuplicatesSetting', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        upgradeRequiredDialog.reset();
        mocks.access = { enabled: true, has_access: true, upgrade_required: false };
        mocks.isOn = false;
        mocks.mutateAsync.mockResolvedValue({});
    });

    it.each([
        { access: undefined, isOn: false, next: true },
        { access: noPlan, isOn: true, next: false }
    ])('saves $next at once, also when the plan no longer has Exie', async ({ access, isOn, next }) => {
        // Arrange
        mocks.access = access ?? mocks.access;
        mocks.isOn = isOn;
        render(AssistantDuplicatesSetting, props);

        // Act
        await userEvent.click(screen.getByRole('switch', { name: 'Let Exie look for duplicates' }));

        // Assert
        expect(mocks.mutateAsync).toHaveBeenCalledWith({ assistant_duplicates_enabled: next });
        await waitFor(() => expect(toast.success).toHaveBeenCalledOnce());
    });

    it('offers the upgrade when the plan has no Exie', async () => {
        // Arrange
        mocks.access = noPlan;
        render(AssistantDuplicatesSetting, props);

        // Act
        await userEvent.click(screen.getByText('Upgrade now'));

        // Assert
        expect(screen.getByRole('switch')).toBeDisabled();
        expect(upgradeRequiredDialog.open).toBe(true);
        expect(upgradeRequiredDialog.message).toBe(noPlan.message);
    });

    it.each([
        { opensUpgrade: true, status: 426 },
        { opensUpgrade: false, status: 500 }
    ])('explains a failed save with status $status', async ({ opensUpgrade, status }) => {
        // Arrange
        mocks.mutateAsync.mockRejectedValue(Object.assign(new ProblemDetails(), { status }));
        render(AssistantDuplicatesSetting, props);

        // Act
        await userEvent.click(screen.getByRole('switch'));

        // Assert
        await waitFor(() => expect(mocks.mutateAsync).toHaveBeenCalledOnce());
        expect(upgradeRequiredDialog.open).toBe(opensUpgrade);
        expect(vi.mocked(toast.error).mock.calls).toHaveLength(opensUpgrade ? 0 : 1);
        expect(screen.getByRole('switch')).not.toBeChecked();
    });

    it('shows nothing on a server without Exie', () => {
        // Arrange
        mocks.access = { enabled: false, has_access: false, upgrade_required: false };

        // Act
        render(AssistantDuplicatesSetting, props);

        // Assert
        expect(screen.queryByRole('switch')).toBeNull();
    });
});
