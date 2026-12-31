<script lang="ts">
    import type { Component } from 'svelte';

    import { QueryClient, QueryClientProvider } from '@tanstack/svelte-query';

    import * as Tooltip from '#comp/ui/tooltip/index.ts';

    interface Props {
        page: Component;
    }

    let { page: Page }: Props = $props();

    const client = new QueryClient({
        defaultOptions: {
            queries: {
                gcTime: 0,
                retry: false
            }
        }
    });
</script>

<QueryClientProvider {client}>
    <Tooltip.Provider>
        <Page />
    </Tooltip.Provider>
</QueryClientProvider>
