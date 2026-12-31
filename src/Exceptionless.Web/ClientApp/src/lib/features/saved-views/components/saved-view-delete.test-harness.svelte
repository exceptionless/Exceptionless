<script lang="ts">
    import type { ColumnVisibilityState, StockFeatures, Table } from '@tanstack/svelte-table';

    import { page } from '$app/state';
    import { QueryClient, setQueryClientContext } from '@tanstack/svelte-query';

    import * as Tooltip from '#comp/ui/tooltip/index.ts';

    import { type SavedViewQueryParams, useSavedViews } from '../use-saved-views.svelte';
    import SavedViewPicker from './saved-view-picker.svelte';

    interface Props {
        /** The list page that the views open under. Without it, as on Stream, the `saved` query parameter selects the view. */
        baseHref?: string;
    }

    let { baseHref }: Props = $props();

    export const client = new QueryClient({
        defaultOptions: {
            queries: {
                retry: false
            }
        }
    });
    setQueryClientContext(client);

    const queryParams: SavedViewQueryParams = $state({
        filter: 'level:error',
        saved: page.url.searchParams.get('saved'),
        update: (values, options) => {
            Object.assign(queryParams, values);
            queryParamsHistory = options?.history;
        }
    });
    let queryParamsHistory = $state<'push' | 'replace'>();
    let columnVisibility = $state<ColumnVisibilityState>({});
    let showChart = $state(true);
    let showStats = $state(true);
    const savedViewsState = useSavedViews({
        get baseHref() {
            return baseHref;
        },
        filterCacheKey: (filter) => filter ?? '',
        getAvailableColumnIds: () => ['user'],
        getColumnVisibility: () => columnVisibility,
        getShowChart: () => showChart,
        getShowStats: () => showStats,
        queryParams,
        setColumnVisibility: (visibility) => (columnVisibility = visibility),
        setShowChart: (show) => (showChart = show),
        setShowStats: (show) => (showStats = show),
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
<output aria-label="Open view">{savedViewsState.activeSavedView?.name ?? 'None'}</output>
<output aria-label="Panels">{showChart ? 'Chart' : 'No chart'}, {showStats ? 'stats' : 'no stats'}</output>
<output aria-label="User column">{columnVisibility.user === false ? 'Hidden' : 'Visible'}</output>
<output aria-label="Query parameters history">{queryParamsHistory ?? 'default'}</output>
<output aria-label="Query parameters">{JSON.stringify(queryParams)}</output>
