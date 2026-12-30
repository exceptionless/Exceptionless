<script lang="ts">
    import type { StockFeatures, Table } from '@tanstack/svelte-table';

    import { page } from '$app/state';
    import { QueryClient, setQueryClientContext } from '@tanstack/svelte-query';

    import * as Tooltip from '#comp/ui/tooltip/index.ts';

    import SavedViewPicker from './components/saved-view-picker.svelte';
    import { type SavedViewQueryParams, useSavedViews, type UseSavedViewsOptions } from './use-saved-views.svelte';

    interface Props {
        applyFilters?: UseSavedViewsOptions['applyFilters'];
        normalizeSavedView?: UseSavedViewsOptions['normalizeSavedView'];
    }

    let { applyFilters, normalizeSavedView }: Props = $props();

    export const client = new QueryClient({
        defaultOptions: {
            queries: {
                retry: false
            }
        }
    });
    setQueryClientContext(client);

    const queryParams: SavedViewQueryParams = $state({
        filter: null,
        get saved() {
            return page.url.searchParams.get('saved');
        },
        set saved(_value) {}
    });
    const savedViewsState = useSavedViews({
        get applyFilters() {
            return applyFilters;
        },
        baseHref: '/event',
        filterCacheKey: (filter) => filter ?? '',
        get normalizeSavedView() {
            return normalizeSavedView;
        },
        queryParams,
        get slug() {
            return page.url.pathname.split('/')[2];
        },
        updateFilterCache: () => undefined,
        view: 'events'
    });
    const table = {
        getAllLeafColumns: () => []
    } as unknown as Table<StockFeatures, object>;
</script>

<Tooltip.Provider>
    <SavedViewPicker
        activeSavedView={savedViewsState.activeSavedView}
        autoFillColumnId={null}
        filters={[]}
        isModified={false}
        onClearSavedView={savedViewsState.handleClearSavedView}
        onLoadView={savedViewsState.handleLoadView}
        onResetToSaved={savedViewsState.handleResetToSaved}
        onSavedViewUpdated={savedViewsState.handleSavedViewUpdated}
        savedViews={savedViewsState.savedViews}
        setAutoFillColumnId={savedViewsState.setAutoFillColumnId}
        columnFormats={savedViewsState.columnFormats}
        setColumnFormats={savedViewsState.setColumnFormats}
        setWrappedColumnIds={savedViewsState.setWrappedColumnIds}
        {table}
        view="events"
        wrappedColumnIds={[]}
    />
</Tooltip.Provider>
<output>
    {#if savedViewsState.isMissing}
        Missing
    {:else if savedViewsState.activeSavedView}
        {savedViewsState.activeSavedView.name} {savedViewsState.hydratedSavedViewId ? 'ready' : 'loading'}
    {:else}
        No view
    {/if}
</output>
