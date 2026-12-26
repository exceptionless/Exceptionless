<script lang="ts">
    import type { Component, Snippet } from 'svelte';

    import { type QueryClient, QueryClientProvider } from '@tanstack/svelte-query';

    import * as Tooltip from '#comp/ui/tooltip/index.ts';

    interface Props {
        client: QueryClient;
        Layout: Component<{ children: Snippet }>;
        Page?: Component;
    }

    let { client, Layout, Page }: Props = $props();
</script>

<QueryClientProvider {client}>
    <Tooltip.Provider>
        <Layout>
            {#if Page}
                <Page />
            {:else}
                <input aria-label="Unsaved input" />
            {/if}
        </Layout>
    </Tooltip.Provider>
</QueryClientProvider>
