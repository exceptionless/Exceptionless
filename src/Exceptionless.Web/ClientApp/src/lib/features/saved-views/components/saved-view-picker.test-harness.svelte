<script lang="ts">
    import type { StockFeatures, Table } from '@tanstack/svelte-table';

    import { page } from '$app/state';
    import { QueryClient, setQueryClientContext } from '@tanstack/svelte-query';

    import * as Tooltip from '#comp/ui/tooltip/index.ts';

    import { type SavedViewQueryParams, useSavedViews } from '../use-saved-views.svelte';
    import SavedViewPicker from './saved-view-picker.svelte';

    export const client = new QueryClient({
        defaultOptions: {
            queries: {
                retry: false
            }
        }
    });
    setQueryClientContext(client);

    const queryParams: SavedViewQueryParams = $state({
        filter: null
    });
    const savedViewsState = useSavedViews({
        filterCacheKey: (filter) => filter ?? '',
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
        setWrappedColumnIds={savedViewsState.setWrappedColumnIds}
        {table}
        view="events"
        wrappedColumnIds={[]}
    />
</Tooltip.Provider>
<output>{savedViewsState.activeSavedView && savedViewsState.hydratedSavedViewId ? `${savedViewsState.activeSavedView.name} ready` : 'Not ready'}</output>
