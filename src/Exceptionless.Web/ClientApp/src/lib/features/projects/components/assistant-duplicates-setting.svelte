<script lang="ts">
    import type { ProblemDetails } from '@foundatiofx/fetchclient';

    import { toast } from 'svelte-sonner';

    import { A } from '#comp/typography/index.ts';
    import * as Field from '#comp/ui/field/index.ts';
    import { Switch } from '#comp/ui/switch/index.ts';
    import { getAssistantAccessQuery } from '#features/assistant/api.svelte.ts';
    import { showBillingDialogOnUpgradeProblem, showUpgradeDialog } from '#features/billing/upgrade-required.svelte.ts';
    import { getProjectStackingQuery, putProjectStackingMutation } from '#features/projects/api.svelte.ts';

    interface Props {
        organizationId: string;
        projectId: string;
    }

    const DOCS_URL = 'https://exceptionless.com/docs/managing-stacks/#let-exie-look-for-duplicates';

    let { organizationId, projectId }: Props = $props();

    const route = {
        get id() {
            return projectId;
        }
    };
    const stackingQuery = getProjectStackingQuery({
        route
    });
    const update = putProjectStackingMutation({
        route
    });
    const accessQuery = getAssistantAccessQuery({
        route: {
            get organizationId() {
                return organizationId;
            }
        }
    });

    const access = $derived(accessQuery.data);
    const isOn = $derived(stackingQuery.data?.assistant_duplicates_enabled === true);
    // A project that moved to a smaller plan can still turn it off.
    const canChange = $derived(!update.isPending && (isOn || access?.has_access === true));

    async function save(enabled: boolean) {
        try {
            await update.mutateAsync({
                assistant_duplicates_enabled: enabled
            });
            toast.success(enabled ? 'Exie looks for duplicates now. What it finds shows with your stacks.' : 'Exie no longer looks for duplicates.');
        } catch (error) {
            if (!showBillingDialogOnUpgradeProblem(error as ProblemDetails, organizationId, () => save(enabled))) {
                toast.error('Could not save the setting. Please try again.');
            }
        }
    }
</script>

<!-- Only where this server has Exie. -->
{#if access?.enabled && stackingQuery.data}
    <Field.Field orientation="horizontal" data-slot="assistant-duplicates">
        <Switch
            aria-describedby="assistant-duplicates-description"
            bind:checked={() => isOn, (checked) => void save(checked)}
            disabled={!canChange}
            id="assistant-duplicates"
        />
        <Field.Content>
            <Field.Label for="assistant-duplicates">Let Exie look for duplicates</Field.Label>
            <Field.Description id="assistant-duplicates-description">
                Finds stacks with the same cause that don't look alike, about once a day when there are new errors. Exie only suggests: you decide what to
                merge. Error types, messages and stack traces are sent to the AI provider.
                <A href={DOCS_URL} rel="noopener noreferrer" target="_blank">Learn more</A>
            </Field.Description>
            {#if !access.has_access}
                <Field.Description>
                    {access.message}
                    {#if access.upgrade_required}
                        <A onclick={() => showUpgradeDialog(organizationId, access.message ?? undefined)}>Upgrade now</A>
                    {/if}
                </Field.Description>
            {/if}
        </Field.Content>
    </Field.Field>
{/if}
