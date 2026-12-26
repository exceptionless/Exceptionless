<script lang="ts">
    import { goto } from '$app/navigation';
    import { resolve } from '$app/paths';
    import { page } from '$app/state';

    import Number from '#comp/formatters/number.svelte';
    import { A, H3, Muted } from '#comp/typography/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import { Spinner } from '#comp/ui/spinner/index.ts';
    import { getEventsByReferenceQuery } from '#features/events/api.svelte.ts';
    import { buildEventDetailsHref } from '#features/events/components/summary/index.ts';
    import Summary from '#features/events/components/summary/summary.svelte';

    import { ALL_TIME_QUERY_VALUE } from '../../../redirect-to-events.svelte.ts';

    const referenceId = $derived(page.params.referenceId || '');
    const eventsQuery = getEventsByReferenceQuery({
        route: {
            get referenceId() {
                return referenceId;
            }
        }
    });
    const events = $derived(eventsQuery.data?.events ?? []);
    const isParentReference = $derived(eventsQuery.data?.isParentReference ?? false);
    const total = $derived(eventsQuery.data?.total ?? 0);
    const eventListFilter = $derived(`${isParentReference ? 'ref.parent' : 'reference'}:"${referenceId}"`);
    const eventListHref = $derived(`${resolve('/(app)/event')}?filter=${encodeURIComponent(eventListFilter)}&limit=20&time=${ALL_TIME_QUERY_VALUE}`);
    let redirectedEventId = $state<string>();

    $effect(() => {
        // Opening the only child would send people straight back to the event whose Parent link they followed.
        const event = !isParentReference && events.length === 1 ? events[0] : undefined;
        if (event?.id && event.id !== redirectedEventId) {
            redirectedEventId = event.id;
            void goto(buildEventDetailsHref(event.id), {
                replace: true
            });
        }
    });

    $effect(() => {
        document.title = 'Event Reference - Exceptionless';
    });
</script>

<div class="space-y-6">
    <div class="space-y-2">
        <H3>Event Reference</H3>
        <Muted>{referenceId}</Muted>
    </div>

    {#if eventsQuery.isPending}
        <div class="text-muted-foreground flex items-center gap-2">
            <Spinner class="size-4" />
            <span>Loading events...</span>
        </div>
    {:else if eventsQuery.error}
        <div class="border-destructive/40 bg-destructive/5 text-destructive rounded-md border p-4 text-sm">Unable to load events for this reference.</div>
    {:else if events.length === 0}
        <div class="space-y-3">
            <Muted>No events were found for this reference.</Muted>
            <Button variant="secondary" href={eventListHref}>Search Events</Button>
        </div>
    {:else if isParentReference || events.length > 1}
        <div class="flex items-center justify-between gap-4">
            <Muted>
                {#if isParentReference}
                    No event has this reference ID. Showing
                    {#if total > events.length}
                        the latest <Number value={events.length} /> of <Number value={total} />
                    {/if}
                    events that name it as their parent.
                {:else}
                    Found <Number value={events.length} /> events for this reference.
                {/if}
            </Muted>
            <Button variant="secondary" href={eventListHref}>View In Events</Button>
        </div>

        <div class="space-y-3">
            {#each events as event (event.id)}
                <div class="rounded-md border p-4">
                    <Summary summary={event} />
                    <A class="mt-2 inline-block" href={buildEventDetailsHref(event.id)}>Open Event</A>
                </div>
            {/each}
        </div>
    {/if}
</div>
