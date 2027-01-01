<script lang="ts">
    import type { ProblemDetails } from '@foundatiofx/fetchclient';

    import type { IFilter } from '#comp/faceted-filter/index.ts';
    import type { AssistantFixResource } from '#features/assistant/controls.svelte.ts';
    import type { PersistentEvent } from '#features/events/models/index.ts';
    import type { Stack } from '#features/stacks/models.ts';

    import { Muted } from '#comp/typography/index.ts';
    import { getStackEventsQuery } from '#features/events/api.svelte.ts';
    import EventsOverview from '#features/events/components/events-overview.svelte';
    import { canKeepLoadedData } from '#features/shared/query-problems.ts';

    import StackCard from './stack-card.svelte';

    interface Props {
        assistantResource?: AssistantFixResource;
        eventId?: null | string;
        filterChanged: (filter: IFilter) => void;
        handleError: (problem: ProblemDetails) => void;
        onDeleted?: () => void;
        onEventLoaded?: (event: PersistentEvent) => void;
        onNavigate?: (eventId: string) => void;
        onStackLoaded?: (stack: Stack) => void;
        prepareAssistantContext?: () => void;
        stackId: string;
    }

    let {
        assistantResource,
        eventId: initialEventId,
        filterChanged,
        handleError,
        onDeleted,
        onEventLoaded,
        onNavigate,
        onStackLoaded,
        prepareAssistantContext,
        stackId
    }: Props = $props();
    let resolvedAssistantResource = $derived(assistantResource ?? (initialEventId ? 'event' : 'stack'));

    let selectedEventId = $state<null | string>(null);
    let lastStackId = $state('');
    let handledEventsErrorForStackId = $state('');

    const stackEventsQuery = getStackEventsQuery({
        enabled: () => !initialEventId,
        params: {
            limit: 1,
            sort: '-date'
        },
        route: {
            get stackId() {
                return stackId;
            }
        }
    });

    const latestEvent = $derived(stackEventsQuery.data?.[0]);
    // A link to a merged stack shows the stack it was merged into.
    const currentStackId = $derived(latestEvent?.stack_id ?? stackId);

    $effect(() => {
        if (initialEventId) {
            selectedEventId = initialEventId;
        } else if (stackId !== lastStackId) {
            lastStackId = stackId;
            handledEventsErrorForStackId = '';
            selectedEventId = null;
        }
    });

    $effect(() => {
        if (initialEventId || !latestEvent?.id) {
            return;
        }

        selectedEventId = latestEvent.id;
        onEventLoaded?.(latestEvent);
    });

    $effect(() => {
        if (!selectedEventId && stackEventsQuery.isError && !canKeepLoadedData(stackEventsQuery) && handledEventsErrorForStackId !== stackId) {
            handledEventsErrorForStackId = stackId;
            handleError(stackEventsQuery.error);
        }
    });

    function handleNavigate(newEventId: string) {
        if (onNavigate) {
            onNavigate(newEventId);
        } else {
            selectedEventId = newEventId;
        }
    }
</script>

{#if selectedEventId}
    <EventsOverview
        assistantResource={resolvedAssistantResource}
        expectedStackId={currentStackId}
        {filterChanged}
        id={selectedEventId}
        {handleError}
        {onEventLoaded}
        onNavigate={handleNavigate}
        prepareStackAssistantContext={prepareAssistantContext}
    />
{:else if stackEventsQuery.data && !latestEvent?.id}
    <section>
        <h4 class="text-muted-foreground mb-3 text-sm font-semibold tracking-wide uppercase">Stack</h4>
        <StackCard
            assistantResource={resolvedAssistantResource}
            {filterChanged}
            id={stackId}
            {onDeleted}
            onError={handleError}
            onLoaded={onStackLoaded}
            {prepareAssistantContext}
        />
    </section>
    <Muted class="mt-4">No events available for this stack.</Muted>
{/if}
