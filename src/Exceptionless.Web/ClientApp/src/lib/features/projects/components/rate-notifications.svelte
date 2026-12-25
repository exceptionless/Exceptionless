<script lang="ts">
    import Pencil from '@lucide/svelte/icons/pencil';
    import Plus from '@lucide/svelte/icons/plus';
    import Trash2 from '@lucide/svelte/icons/trash-2';
    import { toast } from 'svelte-sonner';

    import type { RateNotification } from '#features/projects/models.ts';

    import { H4, Muted } from '#comp/typography/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import RateNotificationDialog from '#features/projects/components/dialogs/rate-notification-dialog.svelte';
    import { addOrReplaceRateNotification, describeRateNotification, formatMinutes, MAX_RATE_NOTIFICATIONS } from '#features/projects/rate-notifications.ts';

    interface Props {
        /** Whether no emails can be sent. Rules can still be removed. */
        disabled?: boolean;
        isSaving?: boolean;
        rules: RateNotification[];
        save: (rules: RateNotification[]) => Promise<void>;
    }

    let { disabled = false, isSaving = false, rules, save }: Props = $props();

    let section = $state<HTMLElement>();
    let showDialog = $state(false);
    let editing = $state.raw<RateNotification>();

    function openDialog(rule?: RateNotification) {
        editing = rule;
        showDialog = true;
    }

    async function remove(rule: RateNotification) {
        // The button is disabled during the save and then gone, which would lose the keyboard focus.
        section?.focus({
            preventScroll: true
        });

        try {
            await save(rules.filter((other) => other !== rule));
        } catch {
            toast.error('Error removing the rate notification. Please try again.');
        }
    }
</script>

<div bind:this={section} class="space-y-4 outline-none" role="group" aria-labelledby="rate-notifications-title" tabindex="-1">
    <div>
        <H4 id="rate-notifications-title">Rate Notifications</H4>
        <Muted>Get an email when this project receives many events in a short time.</Muted>
    </div>

    {#if rules.length > 0}
        <ul class="space-y-3" aria-label="Rate notifications">
            {#each rules as rule, index (index)}
                {@const description = describeRateNotification(rule)}
                <li class="flex items-center justify-between gap-2 rounded-lg border p-4">
                    <div class:opacity-60={disabled}>
                        <div class="text-sm font-medium">{description}</div>
                        <Muted class="text-xs">Waits {formatMinutes(rule.cooldown_minutes)} before the next email.</Muted>
                    </div>
                    <div class="flex shrink-0 gap-1">
                        <Button
                            aria-label="Edit {description}"
                            disabled={disabled || isSaving}
                            onclick={() => openDialog(rule)}
                            size="icon"
                            title="Edit"
                            variant="ghost"
                        >
                            <Pencil />
                        </Button>
                        <Button aria-label="Remove {description}" disabled={isSaving} onclick={() => remove(rule)} size="icon" title="Remove" variant="ghost">
                            <Trash2 />
                        </Button>
                    </div>
                </li>
            {/each}
        </ul>
    {/if}

    {#if rules.length < MAX_RATE_NOTIFICATIONS}
        <Button disabled={disabled || isSaving} onclick={() => openDialog()} variant="outline">
            <Plus />
            Add Rate Notification
        </Button>
    {:else}
        <Muted>You can have at most {MAX_RATE_NOTIFICATIONS} rate notifications for each project.</Muted>
    {/if}
</div>

{#if showDialog}
    <RateNotificationDialog bind:open={showDialog} rule={editing} save={(rule) => save(addOrReplaceRateNotification(rules, rule, editing))} />
{/if}
