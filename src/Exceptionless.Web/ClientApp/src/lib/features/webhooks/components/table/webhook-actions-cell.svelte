<script lang="ts">
    import EllipsisIcon from '@lucide/svelte/icons/ellipsis';
    import Send from '@lucide/svelte/icons/send';
    import X from '@lucide/svelte/icons/x';
    import { toast } from 'svelte-sonner';

    import type { Webhook } from '#features/webhooks/models.ts';

    import { Button } from '#comp/ui/button/index.ts';
    import * as DropdownMenu from '#comp/ui/dropdown-menu/index.ts';
    import { showBillingDialogOnUpgradeProblem } from '#features/billing/upgrade-required.svelte.ts';
    import { getProblemMessage } from '#features/shared/validation.ts';
    import { deleteWebhook, testWebhook } from '#features/webhooks/api.svelte.ts';

    import RemoveWebhookDialog from '../dialogs/remove-webhook-dialog.svelte';

    interface Props {
        webhook: Webhook;
    }

    let { webhook }: Props = $props();
    let showRemoveWebhookDialog = $state(false);

    const removeWebhook = deleteWebhook({
        route: {
            get ids() {
                return [webhook.id!];
            }
        }
    });

    const sendTestWebhook = testWebhook({
        route: {
            get id() {
                return webhook.id;
            }
        }
    });

    async function remove() {
        await removeWebhook.mutateAsync();
        toast.success('Successfully deleted webhook');
    }

    async function sendTest() {
        try {
            const { status_code } = await sendTestWebhook.mutateAsync();
            if (!status_code) {
                toast.error('The webhook URL could not be reached or did not respond within 5 seconds.');
            } else if (status_code >= 200 && status_code < 300) {
                toast.success(`Test sent. The webhook URL responded with status code ${status_code}.`);
            } else {
                toast.error(`Test failed. The webhook URL responded with status code ${status_code}.`);
            }
        } catch (error) {
            if (showBillingDialogOnUpgradeProblem(error, webhook.organization_id, sendTest)) {
                return;
            }

            toast.error(getProblemMessage(error, 'Error sending test. Please try again.'));
        }
    }
</script>

<DropdownMenu.Root>
    <DropdownMenu.Trigger>
        {#snippet child({ props })}
            <Button {...props} variant="ghost" size="icon" class="relative size-8 p-0">
                <span class="sr-only">Open menu</span>
                <EllipsisIcon />
            </Button>
        {/snippet}
    </DropdownMenu.Trigger>
    <DropdownMenu.Content align="end">
        <DropdownMenu.Item onclick={sendTest} disabled={sendTestWebhook.isPending}>
            <Send class="size-4" />
            Send Test
        </DropdownMenu.Item>
        <DropdownMenu.Item onclick={() => (showRemoveWebhookDialog = true)} disabled={removeWebhook.isPending}>
            <X class="size-4" />
            Delete
        </DropdownMenu.Item>
    </DropdownMenu.Content>
</DropdownMenu.Root>

{#if showRemoveWebhookDialog}
    <RemoveWebhookDialog bind:open={showRemoveWebhookDialog} url={webhook.url} {remove} />
{/if}
