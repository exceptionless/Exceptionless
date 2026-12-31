<script lang="ts">
    import { type QueryClient, QueryClientProvider } from '@tanstack/svelte-query';

    import * as Tooltip from '#comp/ui/tooltip/index.ts';
    import StackDetailSheet from '#features/stacks/components/stack-detail-sheet.svelte';

    import EventDetailSheet from './event-detail-sheet.svelte';

    interface Props {
        client: QueryClient;
        onError: (problem: unknown) => void;
        sheet: 'event' | 'stack';
    }

    let { client, onError, sheet }: Props = $props();
</script>

<QueryClientProvider {client}>
    <Tooltip.Provider>
        {#if sheet === 'event'}
            <EventDetailSheet eventId="event-id" filterChanged={() => {}} onClose={() => {}} {onError} />
        {:else}
            <StackDetailSheet filterChanged={() => {}} onClose={() => {}} {onError} stackId="stack-id" />
        {/if}
    </Tooltip.Provider>
</QueryClientProvider>
