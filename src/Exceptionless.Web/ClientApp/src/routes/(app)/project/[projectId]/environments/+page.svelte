<script lang="ts">
    import { page } from '$app/state';
    import Plus from '@lucide/svelte/icons/plus';
    import { toast } from 'svelte-sonner';

    import type { DiscardedEnvironment, NewProjectEnvironment, UpdateProjectEnvironmentSettings } from '#features/projects/models.ts';

    import { A, H4, Muted } from '#comp/typography/index.ts';
    import * as AlertDialog from '#comp/ui/alert-dialog/index.ts';
    import { Button, buttonVariants } from '#comp/ui/button/index.ts';
    import { getProjectCountQuery, getProjectMatchingEventCount } from '#features/events/api.svelte.ts';
    import RemoveEventDialog from '#features/events/components/dialogs/remove-event-dialog.svelte';
    import { EnvironmentFilter } from '#features/events/components/filters/models.svelte.ts';
    import {
        deleteProjectEnvironment,
        getProjectDiscardedEnvironments,
        getProjectQuery,
        patchProjectEnvironment,
        postProjectEnvironment,
        putProjectEnvironmentSettings
    } from '#features/projects/api.svelte.ts';
    import AddEnvironmentDialog from '#features/projects/components/environments/add-environment-dialog.svelte';
    import DiscardedEnvironmentsTable from '#features/projects/components/environments/discarded-environments-table.svelte';
    import EnvironmentSettings from '#features/projects/components/environments/environment-settings.svelte';
    import EnvironmentsTable from '#features/projects/components/environments/environments-table.svelte';
    import { buildEnvironmentRows, type EnvironmentRow, getDiscardUnlistedWarning, splitDiscardedEnvironments } from '#features/projects/environments.ts';
    import * as agg from '#features/shared/api/aggregations.ts';
    import { postBulkOperation } from '#features/tasks/api.svelte.ts';
    import { BulkOperationSelectionKind, EVENTS_DELETE_OPERATION } from '#features/tasks/models.ts';
    import { getProblemMessage } from '#shared/validation.ts';

    const projectId = $derived(page.params.projectId || '');
    const request = {
        route: {
            get id() {
                return projectId;
            }
        }
    };

    const projectQuery = getProjectQuery(request);
    const discardedQuery = getProjectDiscardedEnvironments(request);
    const observedQuery = getProjectCountQuery({
        params: {
            aggregations: 'terms:(environment~100 max:date)',
            time: '[now-30d TO now]'
        },
        route: {
            get projectId() {
                return projectId;
            }
        }
    });

    const addEnvironment = postProjectEnvironment(request);
    const updateEnvironment = patchProjectEnvironment(request);
    const removeEnvironment = deleteProjectEnvironment(request);
    const updateSettings = putProjectEnvironmentSettings(request);

    const startBulk = postBulkOperation();

    let environmentToRemove = $state<EnvironmentRow>();
    let eventsToDelete = $state<{ count: number; filter: string; name: string; organizationId: string; projectId: string }>();
    let showDeleteEventsDialog = $state(false);
    let isCountingEvents = $state(false);
    // The latest delete click owns the confirmation. A count that finishes after a newer click is dropped.
    let countRequest = 0;
    let showRemoveDialog = $state(false);
    let showAddDialog = $state(false);
    let addName = $state('');
    let pendingSettings = $state<UpdateProjectEnvironmentSettings>();
    let showDiscardDialog = $state(false);
    // Changing this remounts the controls so a switch that was cancelled or failed to save goes back to the saved value.
    let controlsVersion = $state(0);

    const project = $derived(projectQuery.data);
    const busy = $derived(addEnvironment.isPending || updateEnvironment.isPending || removeEnvironment.isPending || updateSettings.isPending);
    const observed = $derived(
        agg.terms(observedQuery.data?.aggregations, 'terms_environment')?.buckets?.map((bucket) => ({
            count: bucket.total ?? 0,
            key: bucket.key,
            lastSeen: agg.max<string>(bucket.aggregations, 'max_date')?.value
        })) ?? []
    );
    const rows = $derived(buildEnvironmentRows(project?.environments, observed));
    const discarded = $derived(splitDiscardedEnvironments(discardedQuery.data?.environments));
    const discardWarning = $derived(getDiscardUnlistedWarning(rows, observedQuery.isSuccess));
    const hasDiscarded = $derived(discarded.named.length > 0 || !!discarded.unspecified || (discardedQuery.data?.other_events ?? 0) > 0);
    const showDiscarded = $derived(!!project?.discard_unlisted_environments || hasDiscarded);

    async function add(name: string, display = name) {
        try {
            await addEnvironment.mutateAsync({
                name,
                notify: project?.notify_other_environments ?? true
            });
            toast.success(`Added ${display}.`);
        } catch {
            toast.error(`Unable to add ${display}. Please try again.`);
        }
    }

    async function addFromDialog(environment: NewProjectEnvironment) {
        await addEnvironment.mutateAsync(environment);
        toast.success(`Added ${environment.name}.`);
    }

    async function allow(environment: DiscardedEnvironment) {
        await add(environment.name ?? environment.key!, environment.name ?? environment.key!);
    }

    function cancelDiscard() {
        pendingSettings = undefined;
        controlsVersion++;
    }

    function openAddDialog(name = '') {
        addName = name;
        showAddDialog = true;
    }

    function requestChange(settings: UpdateProjectEnvironmentSettings) {
        if (settings.discard_unlisted_environments && discardWarning) {
            pendingSettings = settings;
            showDiscardDialog = true;
            return;
        }

        return change(settings);
    }

    // A confirmation belongs to the project it was counted in.
    $effect(() => {
        if (eventsToDelete && eventsToDelete.projectId !== projectId) {
            eventsToDelete = undefined;
            showDeleteEventsDialog = false;
        }
    });

    // Cancel, Escape and clicking outside all close the dialog without confirming.
    $effect(() => {
        if (!showDiscardDialog && pendingSettings) {
            cancelDiscard();
        }
    });

    async function change(settings: UpdateProjectEnvironmentSettings) {
        try {
            await updateSettings.mutateAsync(settings);
            toast.success('Environment settings saved.');
        } catch {
            toast.error('Unable to save the environment settings. Please try again.');
            controlsVersion++;
        }
    }

    // The filter is the same one the events page builds for an environment: the name is lowercased and quoted when needed,
    // and the search matches environment names without regard to case, so exactly this environment's events match.
    async function confirmDeleteEvents(row: EnvironmentRow) {
        // Pin the scope that is counted, so the delete can't run against another project if the page moves on while counting.
        const scope = {
            organizationId: project?.organization_id,
            projectId
        };
        if (!scope.organizationId) {
            return;
        }

        const request = ++countRequest;
        eventsToDelete = undefined;
        showDeleteEventsDialog = false;
        isCountingEvents = true;
        try {
            const filter = new EnvironmentFilter([row.name]).toFilter();
            const count = await getProjectMatchingEventCount(scope.projectId, filter);
            if (request !== countRequest || scope.projectId !== projectId) {
                return;
            }

            eventsToDelete = {
                count,
                filter,
                name: row.name,
                organizationId: scope.organizationId,
                projectId: scope.projectId
            };
            showDeleteEventsDialog = true;
        } catch (error) {
            if (request === countRequest) {
                toast.error(getProblemMessage(error, `Unable to count the events in ${row.name}. Please try again.`));
            }
        } finally {
            if (request === countRequest) {
                isCountingEvents = false;
            }
        }
    }

    async function confirmDiscard() {
        const settings = pendingSettings;
        pendingSettings = undefined;
        showDiscardDialog = false;
        if (settings) {
            await change(settings);
        }
    }

    function confirmRemove(row: EnvironmentRow) {
        environmentToRemove = row;
        showRemoveDialog = true;
    }

    async function deleteEvents() {
        const target = eventsToDelete;
        if (!target || target.projectId !== projectId) {
            return;
        }

        try {
            await startBulk.mutateAsync({
                organization_id: target.organizationId,
                project_id: target.projectId,
                selection: {
                    filter: target.filter,
                    kind: BulkOperationSelectionKind.Filter
                },
                type: EVENTS_DELETE_OPERATION
            });
        } catch (error) {
            // For example another delete is already running for this project.
            toast.error(getProblemMessage(error, `Unable to start deleting the events in ${target.name}.`));
            return;
        }

        toast.success(`Deleting ~${Intl.NumberFormat().format(target.count)} events in ${target.name}. Progress is shown at the bottom of the page.`);
    }

    async function remove() {
        if (!environmentToRemove) {
            return;
        }

        const name = environmentToRemove.name;
        try {
            await removeEnvironment.mutateAsync(name);
            toast.success(`Removed ${name}. Its events were not changed.`);
            showRemoveDialog = false;
            environmentToRemove = undefined;
        } catch {
            toast.error(`Unable to remove ${name}. Please try again.`);
        }
    }

    async function toggleNotify(row: EnvironmentRow, notify: boolean) {
        try {
            await updateEnvironment.mutateAsync({
                changes: {
                    notify
                },
                name: row.name
            });
        } catch {
            toast.error(`Unable to update notifications for ${row.name}. Please try again.`);
            controlsVersion++;
        }
    }
</script>

<div class="space-y-6">
    <div class="flex flex-wrap items-start justify-between gap-4">
        <Muted class="max-w-2xl">
            Track the deployment <A href="https://exceptionless.com/docs/environments/" target="_blank">environments</A> your clients report, choose which ones send
            notifications, and optionally discard the rest.
        </Muted>
        <Button onclick={() => openAddDialog()}>
            <Plus class="size-4" aria-hidden="true" />
            Add Environment
        </Button>
    </div>

    {#key controlsVersion}
        <EnvironmentsTable
            add={(row) => openAddDialog(row.name)}
            busy={busy || isCountingEvents}
            deleteEvents={confirmDeleteEvents}
            discardUnlisted={project?.discard_unlisted_environments ?? false}
            isError={[projectQuery.isError, observedQuery.isError].some(Boolean)}
            isLoading={[projectQuery.isLoading, observedQuery.isLoading].some(Boolean)}
            notifyOtherEnvironments={project?.notify_other_environments ?? true}
            remove={confirmRemove}
            {rows}
            {toggleNotify}
            toggleNotifyOther={(notify) =>
                change({
                    notify_other_environments: notify
                })}
        />
    {/key}

    {#if project}
        <section class="rounded-md border p-4">
            {#key controlsVersion}
                <EnvironmentSettings
                    disabled={busy}
                    discardEventsWithoutEnvironment={project.discard_events_without_environment}
                    discardUnlistedEnvironments={project.discard_unlisted_environments}
                    update={requestChange}
                />
            {/key}
        </section>
    {/if}

    {#if showDiscarded}
        <section class="space-y-3">
            <div class="space-y-1">
                <H4>Discarded in the Last {discardedQuery.data?.retention_days ?? 7} Days</H4>
                <Muted>Clients aren't told when events are discarded. Allow a name to start accepting its events.</Muted>
            </div>
            <DiscardedEnvironmentsTable
                allow={(environment) => allow(environment)}
                {busy}
                isError={discardedQuery.isError}
                isLoading={discardedQuery.isLoading}
                named={discarded.named}
                otherEvents={discardedQuery.data?.other_events}
                otherNames={discardedQuery.data?.other_names}
                otherNamesCapped={discardedQuery.data?.other_names_capped}
                retentionDays={discardedQuery.data?.retention_days ?? 7}
                stopDiscardingUnspecified={() =>
                    change({
                        discard_events_without_environment: false
                    })}
                unspecified={discarded.unspecified}
            />
        </section>
    {/if}
</div>

{#if showAddDialog}
    <AddEnvironmentDialog add={addFromDialog} bind:open={showAddDialog} listedNames={project?.environments?.map((e) => e.name) ?? []} name={addName} />
{/if}

{#if showDeleteEventsDialog && eventsToDelete}
    <RemoveEventDialog bind:open={showDeleteEventsDialog} count={eventsToDelete.count} environment={eventsToDelete.name} matchingFilter remove={deleteEvents} />
{/if}

<AlertDialog.Root bind:open={showDiscardDialog}>
    <AlertDialog.Content>
        <AlertDialog.Header>
            <AlertDialog.Title>Discard Events From Unlisted Environments?</AlertDialog.Title>
            <AlertDialog.Description>
                {#if discardWarning === 'empty-list'}
                    No environments are listed, so <span class="font-medium">every event that has an environment will be discarded</span> until you list them. Clients
                    are told the events were accepted, so nothing will look wrong on their side.
                {:else if discardWarning === 'unknown-activity'}
                    Recent activity could not be loaded, so it is not possible to check which environments are sending events. <span class="font-medium">
                        Events from any environment that is not listed will be discarded
                    </span>. Clients are told the events were accepted, so nothing will look wrong on their side.
                {:else}
                    None of the listed environments has had events in the last 30 days, so <span class="font-medium">
                        events from the environments you are sending now will be discarded
                    </span>. Clients are told the events were accepted, so nothing will look wrong on their side.
                {/if}
                You can turn this off again at any time, but discarded events are not recovered.
            </AlertDialog.Description>
        </AlertDialog.Header>
        <AlertDialog.Footer>
            <AlertDialog.Cancel>Cancel</AlertDialog.Cancel>
            <AlertDialog.Action
                class={buttonVariants({
                    variant: 'destructive'
                })}
                onclick={confirmDiscard}
            >
                Discard Unlisted Environments
            </AlertDialog.Action>
        </AlertDialog.Footer>
    </AlertDialog.Content>
</AlertDialog.Root>

<AlertDialog.Root bind:open={showRemoveDialog}>
    <AlertDialog.Content>
        <AlertDialog.Header>
            <AlertDialog.Title>Remove Environment</AlertDialog.Title>
            <AlertDialog.Description>
                Remove <span class="font-medium">{environmentToRemove?.name}</span> from the list? Its events are not changed or deleted. New events from it will
                follow the settings for environments that are not listed.
            </AlertDialog.Description>
        </AlertDialog.Header>
        <AlertDialog.Footer>
            <AlertDialog.Cancel>Cancel</AlertDialog.Cancel>
            <AlertDialog.Action
                class={buttonVariants({
                    variant: 'destructive'
                })}
                onclick={remove}
            >
                Remove Environment
            </AlertDialog.Action>
        </AlertDialog.Footer>
    </AlertDialog.Content>
</AlertDialog.Root>
