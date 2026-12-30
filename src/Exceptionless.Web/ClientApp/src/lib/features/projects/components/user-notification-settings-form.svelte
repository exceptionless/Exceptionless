<script lang="ts">
    import InfoIcon from '@lucide/svelte/icons/info';
    import { onDestroy, untrack } from 'svelte';
    import { debounce } from 'throttle-debounce';

    import type { NotificationSettings, RateNotification } from '#features/projects/models.ts';

    import ErrorMessage from '#comp/error-message.svelte';
    import { A, H4, Muted } from '#comp/typography/index.ts';
    import * as Alert from '#comp/ui/alert/index.ts';
    import { Skeleton } from '#comp/ui/skeleton/index.ts';
    import { Switch } from '#comp/ui/switch/index.ts';
    import RateNotifications from '#features/projects/components/rate-notifications.svelte';

    interface Props {
        emailNotificationsEnabled?: boolean;
        /** Whether a save for this project has not finished, including one that an earlier form started. */
        hasPendingSave?: boolean;
        hasPremiumFeatures?: boolean;
        projectId: string;
        save: (projectId: string, settings: NotificationSettings) => Promise<void>;
        settings?: NotificationSettings;
        upgrade: () => Promise<void> | void;
    }

    let { emailNotificationsEnabled = true, hasPendingSave = false, hasPremiumFeatures = false, projectId, save, settings, upgrade }: Props = $props();

    // A switch change can still be waiting when the user leaves this project, so keep the project that it belongs to.
    const formProjectId = untrack(() => projectId);
    let errorMessage = $state<string>();

    // Each save replaces all of the settings, so changes are saved one at a time.
    let isSaving = $state(false);
    let hasUnsavedSwitch = $state(false);

    // The settings are out of date until a save that started before this form opened finishes.
    let isWaitingForEarlierSave = $state(untrack(() => hasPendingSave));
    $effect(() => {
        if (!hasPendingSave) {
            isWaitingForEarlierSave = false;
        }
    });

    // Local state for switch values, synced when settings prop changes
    let sendDailySummary = $state(false);
    let reportNewErrors = $state(false);
    let reportCriticalErrors = $state(false);
    let reportEventRegressions = $state(false);
    let reportNewEvents = $state(false);
    let reportCriticalEvents = $state(false);

    // Sync local state when settings prop changes, but keep a switch change that is not saved yet or is being saved
    $effect(() => {
        if (settings && !untrack(() => hasUnsavedSwitch || isSaving)) {
            sendDailySummary = settings.send_daily_summary ?? false;
            reportNewErrors = settings.report_new_errors ?? false;
            reportCriticalErrors = settings.report_critical_errors ?? false;
            reportEventRegressions = settings.report_event_regressions ?? false;
            reportNewEvents = settings.report_new_events ?? false;
            reportCriticalEvents = settings.report_critical_events ?? false;
        }
    });

    // Leaves out the rate notifications, so the server keeps them.
    function getCurrentSettings(): NotificationSettings {
        return {
            report_critical_errors: reportCriticalErrors,
            report_critical_events: reportCriticalEvents,
            report_event_regressions: reportEventRegressions,
            report_new_errors: reportNewErrors,
            report_new_events: reportNewEvents,
            send_daily_summary: sendDailySummary
        };
    }

    function onSwitchChange() {
        hasUnsavedSwitch = true;
        debouncedSave();
    }

    async function saveRateNotifications(rules: RateNotification[]) {
        await saveSettings({
            ...getCurrentSettings(),
            rate_notifications: rules
        });
    }

    async function saveSettings(newSettings: NotificationSettings) {
        isSaving = true;

        try {
            await save(formProjectId, newSettings);
        } finally {
            isSaving = false;
        }
    }

    const debouncedSave = debounce(500, async () => {
        if (isSaving) {
            debouncedSave();
            return;
        }

        errorMessage = undefined;
        hasUnsavedSwitch = false;

        try {
            await saveSettings(getCurrentSettings());
        } catch {
            errorMessage = 'Error saving notification settings. Please try again.';
        }
    });

    // Start a waiting save now, so that the next form for this project knows about it.
    onDestroy(() => {
        debouncedSave.cancel();
        if (hasUnsavedSwitch) {
            saveSettings(getCurrentSettings()).catch(() => {
                // The page shows the error.
            });
        }
    });
</script>

{#if settings?.send_daily_summary !== undefined}
    <div class="space-y-6">
        <ErrorMessage message={errorMessage} />

        <div class="rounded-lg border p-4">
            <div class="flex items-center justify-between">
                <div>
                    <div class="text-sm font-medium">Daily Project Summary</div>
                    <Muted class="text-xs">Receive a daily summary of your project activity.</Muted>
                </div>
                <Switch
                    id="send_daily_summary"
                    bind:checked={sendDailySummary}
                    onCheckedChange={onSwitchChange}
                    disabled={!emailNotificationsEnabled || isWaitingForEarlierSave}
                />
            </div>
        </div>

        <div class="space-y-4">
            <H4>Event Notifications</H4>
            <div class="space-y-3">
                {#if !hasPremiumFeatures}
                    <Alert.Root variant="information">
                        <InfoIcon />
                        <Alert.Title>
                            <A onclick={upgrade}>Upgrade now</A> to enable occurrence level notifications!
                        </Alert.Title>
                    </Alert.Root>
                {/if}
                <div class="rounded-lg border p-4" class:opacity-60={!hasPremiumFeatures}>
                    <div class="flex items-center justify-between">
                        <div>
                            <div class="text-sm font-medium">New Errors</div>
                            <Muted class="text-xs">Notify me when new errors occur in this project.</Muted>
                        </div>
                        <Switch
                            id="report_new_errors"
                            bind:checked={reportNewErrors}
                            onCheckedChange={onSwitchChange}
                            disabled={!emailNotificationsEnabled || !hasPremiumFeatures || isWaitingForEarlierSave}
                        />
                    </div>
                </div>

                <div class="rounded-lg border p-4" class:opacity-60={!hasPremiumFeatures}>
                    <div class="flex items-center justify-between">
                        <div>
                            <div class="text-sm font-medium">Critical Errors</div>
                            <Muted class="text-xs">Notify me when critical errors occur in this project.</Muted>
                        </div>
                        <Switch
                            id="report_critical_errors"
                            bind:checked={reportCriticalErrors}
                            onCheckedChange={onSwitchChange}
                            disabled={!emailNotificationsEnabled || !hasPremiumFeatures || isWaitingForEarlierSave}
                        />
                    </div>
                </div>

                <div class="rounded-lg border p-4" class:opacity-60={!hasPremiumFeatures}>
                    <div class="flex items-center justify-between">
                        <div>
                            <div class="text-sm font-medium">Error Regressions</div>
                            <Muted class="text-xs">Notify me when errors regress in this project.</Muted>
                        </div>
                        <Switch
                            id="report_event_regressions"
                            bind:checked={reportEventRegressions}
                            onCheckedChange={onSwitchChange}
                            disabled={!emailNotificationsEnabled || !hasPremiumFeatures || isWaitingForEarlierSave}
                        />
                    </div>
                </div>

                <div class="rounded-lg border p-4" class:opacity-60={!hasPremiumFeatures}>
                    <div class="flex items-center justify-between">
                        <div>
                            <div class="text-sm font-medium">New Events</div>
                            <Muted class="text-xs">Notify me when new events occur in this project.</Muted>
                        </div>
                        <Switch
                            id="report_new_events"
                            bind:checked={reportNewEvents}
                            onCheckedChange={onSwitchChange}
                            disabled={!emailNotificationsEnabled || !hasPremiumFeatures || isWaitingForEarlierSave}
                        />
                    </div>
                </div>

                <div class="rounded-lg border p-4" class:opacity-60={!hasPremiumFeatures}>
                    <div class="flex items-center justify-between">
                        <div>
                            <div class="text-sm font-medium">Critical Events</div>
                            <Muted class="text-xs">Notify me when critical events occur in this project.</Muted>
                        </div>
                        <Switch
                            id="report_critical_events"
                            bind:checked={reportCriticalEvents}
                            onCheckedChange={onSwitchChange}
                            disabled={!emailNotificationsEnabled || !hasPremiumFeatures || isWaitingForEarlierSave}
                        />
                    </div>
                </div>
            </div>
        </div>

        <RateNotifications
            disabled={!emailNotificationsEnabled || !hasPremiumFeatures}
            isSaving={isSaving || hasUnsavedSwitch || isWaitingForEarlierSave}
            rules={settings.rate_notifications ?? []}
            save={saveRateNotifications}
        />
    </div>
{:else}
    <div class="space-y-6">
        <div class="rounded-lg border p-4">
            <div class="flex items-center justify-between">
                <div class="space-y-1">
                    <Skeleton class="h-5 w-32 rounded" />
                    <Skeleton class="h-4 w-48 rounded" />
                </div>
                <Skeleton class="h-[1.15rem] w-8 rounded-full" />
            </div>
        </div>

        <div class="space-y-4">
            <Skeleton class="h-6 w-40 rounded" />
            <div class="space-y-3">
                <!-- eslint-disable-next-line @stylistic/object-curly-newline -->
                {#each { length: 5 } as name, index (`${name}-${index}`)}
                    <div class="rounded-lg border p-4 opacity-60">
                        <div class="flex items-center justify-between">
                            <div class="space-y-1">
                                <Skeleton class="h-5 w-32 rounded" />
                                <Skeleton class="h-4 w-48 rounded" />
                            </div>
                            <Skeleton class="h-[1.15rem] w-8 rounded-full" />
                        </div>
                    </div>
                {/each}
            </div>
        </div>
    </div>
{/if}
