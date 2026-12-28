<script lang="ts">
    import { resolve } from '$app/paths';
    import ExternalLink from '@lucide/svelte/icons/external-link';
    import Email from '@lucide/svelte/icons/mail';

    import type { IFilter } from '#comp/faceted-filter/index.ts';

    import CopyToClipboardButton from '#comp/copy-to-clipboard-button.svelte';
    import { A, H3 } from '#comp/typography/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Table from '#comp/ui/table/index.ts';
    import * as EventsFacetedFilter from '#features/events/components/filters/index.ts';
    import { formatMeasurement } from '#features/events/event-chart.ts';
    import {
        getErrorType,
        getLocation,
        getMessage,
        getRequestInfoPath,
        getRequestInfoUrl,
        getStackTrace,
        hasErrorOrSimpleError
    } from '#features/events/persistent-event.ts';
    import EnvironmentName from '#features/projects/components/environment-name.svelte';
    import { useEnvironmentDisplayName } from '#features/projects/environment-display.svelte.ts';
    import TagList from '#features/shared/components/tag-list.svelte';

    import type { PersistentEvent } from '../../models/index';

    import LogLevel from '../log-level.svelte';
    import SessionEventDuration from '../session-event-duration.svelte';
    import SimpleStackTrace from '../simple-stack-trace/simple-stack-trace.svelte';
    import SourceMapStatus from '../stack-trace/source-map-status.svelte';
    import StackTrace from '../stack-trace/stack-trace.svelte';

    interface Props {
        event: PersistentEvent;
        filterChanged: (filter: IFilter) => void;
    }

    let { event, filterChanged }: Props = $props();

    let hasError = $derived(hasErrorOrSimpleError(event));
    let errorType = $derived(hasError ? getErrorType(event) : null);
    let stackTrace = $derived(hasError ? getStackTrace(event) : null);

    let isSessionStart = $derived(event.type === 'session');
    let message = $derived(getMessage(event));

    const referencePrefix = '@ref:';
    let references = $derived.by(() => {
        let refs: { id: string; name: string }[] = [];
        Object.entries(event.data || {}).forEach(([key, value]) => {
            if (key.startsWith(referencePrefix)) {
                refs.push({
                    id: value as string,
                    name: key.slice(5)
                });
            }
        });
        return refs;
    });

    let level = $derived(event.data?.['@level']?.toLowerCase());
    let location = $derived(getLocation(event));

    let userInfo = $derived(event.data?.['@user']);
    let userIdentity = $derived(userInfo?.identity);
    let userName = $derived(userInfo?.name);
    let userDescriptionInfo = $derived(event.data?.['@user_description']);
    let userEmail = $derived(userDescriptionInfo?.email_address);
    let userDescription = $derived(userDescriptionInfo?.description);

    let requestUrl = $derived(getRequestInfoUrl(event));
    let requestUrlPath = $derived(getRequestInfoPath(event));
    let version = $derived(event.data?.['@version']);

    function relatedEventsHref(filter: string): string {
        return `${resolve('/(app)/event')}?filter=${encodeURIComponent(`project:${event.project_id} AND (${filter})`)}&time=all`;
    }
    function relationshipHref(referenceId: string): string {
        return `${resolve('/(app)/event/by-ref/[referenceId]', {
            referenceId
        })}?project=${encodeURIComponent(event.project_id)}`;
    }
    const environmentDisplay = useEnvironmentDisplayName({
        environment: () => event.environment,
        projectId: () => event.project_id
    });
</script>

<Table.Root>
    <Table.Body>
        {#if event.environment}
            <Table.Row>
                <Table.Head class="w-40 font-semibold whitespace-nowrap">Environment</Table.Head>
                <Table.Cell class="w-4 pr-0">
                    <EventsFacetedFilter.EnvironmentTrigger changed={filterChanged} label={environmentDisplay.name} value={event.environment} />
                </Table.Cell>
                <Table.Cell><EnvironmentName environment={event.environment} projectId={event.project_id} /></Table.Cell>
            </Table.Row>
        {/if}
        {#if event.outcome}
            <Table.Row><Table.Head>Outcome</Table.Head><Table.Cell></Table.Cell><Table.Cell>{event.outcome}</Table.Cell></Table.Row>
        {/if}
        {#if event.result}
            <Table.Row><Table.Head>Result</Table.Head><Table.Cell></Table.Cell><Table.Cell>{event.result}</Table.Cell></Table.Row>
        {/if}
        {#if event.parent_reference_id}
            <Table.Row>
                <Table.Head>Parent event</Table.Head><Table.Cell></Table.Cell><Table.Cell>
                    <A href={relationshipHref(event.parent_reference_id)}>{event.parent_reference_id}</A>
                </Table.Cell>
            </Table.Row>
        {/if}
        {#if event.root_reference_id}
            <Table.Row>
                <Table.Head>Root event</Table.Head><Table.Cell></Table.Cell><Table.Cell>
                    <A href={relationshipHref(event.root_reference_id)}>{event.root_reference_id}</A> · <A
                        href={relatedEventsHref(`reference:${event.root_reference_id} OR root_reference_id:${event.root_reference_id}`)}
                    >
                        View related events
                    </A>
                </Table.Cell>
            </Table.Row>
        {/if}
        {#if event.reference_id && (event.measurements?.length || event.outcome || event.result || event.parent_reference_id || event.root_reference_id)}
            <Table.Row>
                <Table.Head>Children</Table.Head><Table.Cell></Table.Cell><Table.Cell>
                    <A href={relatedEventsHref(`parent_reference_id:${event.reference_id}`)}>View child events</A>
                </Table.Cell>
            </Table.Row>
        {/if}
        {#each event.measurements ?? [] as measurement (measurement.name)}
            <Table.Row>
                <Table.Head>{measurement.name}</Table.Head><Table.Cell></Table.Cell><Table.Cell>
                    {formatMeasurement(measurement.value, measurement.unit)}
                </Table.Cell>
            </Table.Row>
        {/each}
        {#each Object.entries(event.labels ?? {}) as [name, value] (name)}
            <Table.Row><Table.Head>{name}</Table.Head><Table.Cell></Table.Cell><Table.Cell>{value}</Table.Cell></Table.Row>
        {/each}
        {#if isSessionStart}
            <Table.Row>
                <Table.Head class="w-40 font-semibold whitespace-nowrap">Duration</Table.Head>
                <Table.Cell class="w-4 pr-0"></Table.Cell>
                <Table.Cell>
                    <SessionEventDuration {event} />
                </Table.Cell>
            </Table.Row>
        {/if}
        {#if event.reference_id}
            <Table.Row class="group">
                {#if isSessionStart}
                    <Table.Head class="w-40 font-semibold whitespace-nowrap">Session</Table.Head>
                    <Table.Cell class="w-4 pr-0"><EventsFacetedFilter.SessionTrigger changed={filterChanged} value={event.reference_id} /></Table.Cell>
                {:else}
                    <Table.Head class="w-40 font-semibold whitespace-nowrap">Reference</Table.Head>
                    <Table.Cell class="w-4 pr-0"><EventsFacetedFilter.ReferenceTrigger changed={filterChanged} value={event.reference_id} /></Table.Cell>
                {/if}
                <Table.Cell>
                    <A
                        href={resolve('/(app)/event/by-ref/[referenceId]', {
                            referenceId: event.reference_id
                        })}
                    >
                        {event.reference_id}
                    </A>
                </Table.Cell>
            </Table.Row>
        {/if}
        {#each references as reference (reference.id)}
            <Table.Row class="group">
                {#if reference.name === 'session'}
                    <Table.Head class="w-40 font-semibold whitespace-nowrap">Session</Table.Head>
                    <Table.Cell class="w-4 pr-0"><EventsFacetedFilter.SessionTrigger changed={filterChanged} value={reference.id} /></Table.Cell>
                {:else}
                    <Table.Head class="w-40 font-semibold whitespace-nowrap">{reference.name}</Table.Head>
                    <Table.Cell class="w-4 pr-0"><EventsFacetedFilter.ReferenceTrigger changed={filterChanged} value={reference.id} /></Table.Cell>
                {/if}
                <Table.Cell>
                    <A
                        href={resolve('/(app)/event/by-ref/[referenceId]', {
                            referenceId: reference.id
                        })}
                    >
                        {reference.id}
                    </A>
                </Table.Cell>
            </Table.Row>
        {/each}
        {#if level}
            <Table.Row class="group">
                <Table.Head class="w-40 font-semibold whitespace-nowrap">Level</Table.Head>
                <Table.Cell class="w-4 pr-0"><EventsFacetedFilter.LevelTrigger changed={filterChanged} value={[level]} /></Table.Cell>
                <Table.Cell class="flex items-center"><LogLevel {level}></LogLevel></Table.Cell>
            </Table.Row>
        {/if}
        {#if event.type !== 'error'}
            <Table.Row class="group">
                <Table.Head class="w-40 font-semibold whitespace-nowrap">Event Type</Table.Head>
                <Table.Cell class="w-4 pr-0"><EventsFacetedFilter.TypeTrigger changed={filterChanged} value={[event.type as string]} /></Table.Cell>
                <Table.Cell>{event.type}</Table.Cell>
            </Table.Row>
        {/if}
        {#if hasError}
            <Table.Row class="group">
                <Table.Head class="w-40 font-semibold whitespace-nowrap">Error Type</Table.Head>
                <Table.Cell class="w-4 pr-0"><EventsFacetedFilter.StringTrigger changed={filterChanged} term="error.type" value={errorType} /></Table.Cell>
                <Table.Cell>{errorType}</Table.Cell>
            </Table.Row>
        {/if}
        {#if event.source}
            <Table.Row class="group">
                <Table.Head class="w-40 font-semibold whitespace-nowrap">Source</Table.Head>
                <Table.Cell class="w-4 pr-0"><EventsFacetedFilter.StringTrigger changed={filterChanged} term="source" value={event.source} /></Table.Cell>
                <Table.Cell>{event.source}</Table.Cell>
            </Table.Row>
        {/if}
        {#if !isSessionStart && event.value}
            <Table.Row class="group">
                <Table.Head class="w-40 font-semibold whitespace-nowrap">Value</Table.Head>
                <Table.Cell class="w-4 pr-0"><EventsFacetedFilter.NumberTrigger changed={filterChanged} term="value" value={event.value} /></Table.Cell>
                <Table.Cell>{event.value}</Table.Cell>
            </Table.Row>
        {/if}
        {#if message}
            <Table.Row class="group">
                <Table.Head class="w-40 font-semibold whitespace-nowrap">Message</Table.Head>
                <Table.Cell class="w-4 pr-0"><EventsFacetedFilter.StringTrigger changed={filterChanged} term="message" value={message} /></Table.Cell>
                <Table.Cell class="wrap-anywhere whitespace-normal">{message}</Table.Cell>
            </Table.Row>
        {/if}
        {#if version}
            <Table.Row class="group">
                <Table.Head class="w-40 font-semibold whitespace-nowrap">Version</Table.Head>
                <Table.Cell class="w-4 pr-0"><EventsFacetedFilter.VersionTrigger changed={filterChanged} term="version" value={version} /></Table.Cell>
                <Table.Cell>{version}</Table.Cell>
            </Table.Row>
        {/if}
        {#if location}
            <Table.Row>
                <Table.Head class="w-40 font-semibold whitespace-nowrap">Geo</Table.Head>
                <Table.Cell class="w-4 pr-0"></Table.Cell>
                <Table.Cell>{location}</Table.Cell>
            </Table.Row>
        {/if}
        {#if event.tags?.length}
            <Table.Row class="group">
                <Table.Head class="w-40 font-semibold whitespace-nowrap">Tags</Table.Head>
                <Table.Cell class="w-4 pr-0"></Table.Cell>
                <Table.Cell class="flex flex-wrap items-center justify-start gap-2 overflow-auto">
                    <TagList onTagClick={(tag) => filterChanged(new EventsFacetedFilter.TagFilter([tag]))} tags={event.tags} />
                </Table.Cell>
            </Table.Row>
        {/if}
        {#if requestUrl}
            <Table.Row class="group">
                <Table.Head class="w-40 font-semibold whitespace-nowrap">URL</Table.Head>
                <Table.Cell class="w-4 pr-0"><EventsFacetedFilter.StringTrigger changed={filterChanged} term="path" value={requestUrlPath} /></Table.Cell>
                <Table.Cell class="wrap-anywhere whitespace-normal">
                    {requestUrl}<Button
                        class="ml-1"
                        href={requestUrl}
                        rel="noopener noreferrer"
                        size="sm"
                        target="_blank"
                        title="Open in new window"
                        variant="ghost"
                    >
                        <ExternalLink />
                    </Button>
                </Table.Cell>
            </Table.Row>
        {/if}
    </Table.Body>
</Table.Root>

{#if userEmail || userIdentity || userName || userDescription}
    <H3 class="mt-4 mb-2">User Info</H3>
    <Table.Root>
        <Table.Body>
            {#if userEmail}
                <Table.Row class="group">
                    <Table.Head class="w-40 font-semibold whitespace-nowrap">User Email</Table.Head>
                    <Table.Cell class="w-4 pr-0"><EventsFacetedFilter.StringTrigger changed={filterChanged} term="user.email" value={userEmail} /></Table.Cell>
                    <Table.Cell class="flex items-center">{userEmail}<A href="mailto:{userEmail}" title="Send email to {userEmail}"><Email /></A></Table.Cell>
                </Table.Row>
            {/if}
            {#if userIdentity}
                <Table.Row class="group">
                    <Table.Head class="w-40 font-semibold whitespace-nowrap">User Identity</Table.Head>
                    <Table.Cell class="w-4 pr-0"><EventsFacetedFilter.StringTrigger changed={filterChanged} term="user" value={userIdentity} /></Table.Cell>
                    <Table.Cell>{userIdentity}</Table.Cell>
                </Table.Row>
            {/if}
            {#if userName}
                <Table.Row class="group">
                    <Table.Head class="w-40 font-semibold whitespace-nowrap">User Name</Table.Head>
                    <Table.Cell class="w-4 pr-0"><EventsFacetedFilter.StringTrigger changed={filterChanged} term="user.name" value={userName} /></Table.Cell>
                    <Table.Cell>{userName}</Table.Cell>
                </Table.Row>
            {/if}
            {#if userDescription}
                <Table.Row class="group">
                    <Table.Head class="w-40 font-semibold whitespace-nowrap">User Description</Table.Head>
                    <Table.Cell class="w-4 pr-0">
                        <EventsFacetedFilter.StringTrigger changed={filterChanged} term="user.description" value={userDescription} />
                    </Table.Cell>
                    <Table.Cell>{userDescription}</Table.Cell>
                </Table.Row>
            {/if}
        </Table.Body>
    </Table.Root>
{/if}

{#if hasError}
    <div class="mt-4 flex justify-between">
        <H3>Stack Trace</H3>
        <div class="flex items-center justify-end gap-1.5">
            {#if event.data?.['@error']}
                <SourceMapStatus error={event.data['@error']} projectId={event.project_id} />
            {/if}
            <CopyToClipboardButton size="icon-sm" title="Copy Stack Trace to Clipboard" value={stackTrace} variant="outline"></CopyToClipboardButton>
        </div>
    </div>
    <div class="mt-2 grow text-xs">
        {#if event.data?.['@error']}
            <StackTrace error={event.data['@error']} />
        {:else if event.data?.['@simple_error']}
            <SimpleStackTrace error={event.data?.['@simple_error']} />
        {/if}
    </div>
{/if}
