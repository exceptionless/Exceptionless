import type { ReadonlyURL } from '$app/state';
import type { ColumnOrderState, ColumnSizingState, ColumnVisibilityState } from '@tanstack/svelte-table';

import { afterNavigate, beforeNavigate, goto } from '$app/navigation';
import { page } from '$app/state';
import { tick, untrack } from 'svelte';
import { toast } from 'svelte-sonner';
import { SvelteMap, SvelteSet, SvelteURL } from 'svelte/reactivity';

import type { IFilter } from '#comp/faceted-filter/index.ts';

import {
    applyTimeFilter,
    buildFilterCacheKey,
    deserializeFilters,
    getFiltersFromCache,
    serializeFilters,
    toFilter,
    toUngroupedFilter
} from '#features/events/components/filters/helpers.svelte.ts';
import { getVisibleUrl } from '#features/navigation/visible-url.ts';
import { organization } from '#features/organizations/context.svelte.ts';
import { updateShallowHistory } from '#features/shared/history-state.ts';
import { getMeQuery } from '#features/users/api.svelte.ts';

import type { AutoFillColumnSelection, ColumnFormats, WrappedColumnIds } from './column-settings';
import type { SavedView } from './models';

import { getSavedViewsByViewQuery, isSavedViewDeleted, isSavedViewRemoved } from './api.svelte';
import {
    columnOrdersEqual,
    filterAvailableColumnIds,
    filterAvailableColumnRecord,
    getSavedAutoFillColumnSelection,
    getSavedColumnFormats,
    getSavedColumnOrder,
    getSavedColumnSizing,
    getSavedColumnVisibility,
    getSavedWrappedColumnIds,
    normalizeColumnSizing,
    resolveAvailableAutoFillColumnSelection,
    resolveAvailableColumnOrder,
    resolveSavedViewColumnOrder,
    savedViewColumnSizingEqual,
    savedViewColumnWrappingEqual
} from './column-settings';
import {
    applyFilterChanges,
    applyFilterOrder,
    applyRecordChanges,
    applyWrappedColumnChanges,
    buildFilterChanges,
    buildFilterOverrideBaselines,
    buildRecordChanges,
    buildWrappedColumnChanges,
    clearSavedViewDraft,
    getFilterOrder,
    getMatchingFilterOverrideKeys,
    getSavedViewDraft,
    mergeFilterOverrides,
    mergePendingSavedViewDraftEdits,
    type PendingSavedViewDraftTouches,
    type SavedViewDraft,
    type SavedViewDraftIdentity,
    saveSavedViewDraft
} from './saved-view-drafts';
import { savedViewHref, savedViewResolvedSlug } from './slugs';

export interface SavedViewQueryParams {
    filter: null | string | undefined;
    filters?: null | string | undefined;
    saved?: null | string | undefined;
    sort?: null | string;
    time?: null | string;
    update?: (values: Partial<SavedViewQueryParams>, options?: { history?: 'push' | 'replace' }) => void;
}

export interface UseSavedViewsOptions {
    applyFilters?: (filters: IFilter[], options?: { history?: 'push' | 'replace' }) => void;
    baseHref?: string;
    defaultAutoFillColumnId?: string;
    defaultColumnVisibility?: ColumnVisibilityState;
    defaultFilter?: null | string;
    defaultTime?: null | string;
    filterCacheKey: (filter: null | string) => string;
    getAvailableColumnIds?: () => string[];
    getColumnOrder?: () => ColumnOrderState;
    getColumnSizing?: () => ColumnSizingState;
    getColumnVisibility?: () => ColumnVisibilityState;
    getFilter?: () => null | string;
    getFilterDefinitions?: () => string;
    getShowChart?: () => boolean;
    getShowStats?: () => boolean;
    getSort?: () => null | string | undefined;
    getTime?: () => null | string | undefined;
    normalizeSavedView?: (view: SavedView) => SavedView;
    queryParams: SavedViewQueryParams;
    setColumnOrder?: (order: ColumnOrderState) => void;
    setColumnSizing?: (sizing: ColumnSizingState) => void;
    setColumnVisibility?: (visibility: ColumnVisibilityState) => void;
    setShowChart?: (show: boolean) => void;
    setShowStats?: (show: boolean) => void;
    slug?: string;
    updateFilterCache: (key: string, filters: IFilter[]) => void;
    view: string;
}

export interface UseSavedViewsReturn {
    activeSavedView: SavedView | undefined;
    autoFillColumnId: AutoFillColumnSelection;
    canModifySavedView: boolean;
    columnFormats: ColumnFormats;
    handleClearSavedView: () => Promise<void>;
    handleLoadView: (view: SavedView) => void;
    handleResetToSaved: () => void;
    handleSavedViewUpdated: (view: SavedView) => void;
    hydratedSavedViewId: string | undefined;
    isEnabled: boolean;
    isError: boolean;
    isLoading: boolean;
    isMissing: boolean;
    isModified: boolean;
    savedViews: SavedView[];
    setAutoFillColumnId: (columnId: AutoFillColumnSelection) => void;
    setColumnFormats: (columnFormats: ColumnFormats) => void;
    setWrappedColumnIds: (columnIds: WrappedColumnIds) => void;
    wrappedColumnIds: WrappedColumnIds;
}

interface InitialQueryState {
    draftGeneratedFilter: boolean;
    filterDefinitions: string;
    sort: null | string;
    url: URL;
    viewId: string;
}

type PendingDraftField = NonNullable<PendingSavedViewDraftTouches['fields']>[number];

type PendingDraftRecordField = keyof NonNullable<PendingSavedViewDraftTouches['recordKeys']>;

interface PendingDraftTracker {
    columnOrderBaseline: ColumnOrderState | undefined;
    previousDraft: SavedViewDraft | undefined;
    previousFilterDefinitions: string;
    touchedFields: Set<PendingDraftField>;
    touchedFilterKeys: Set<string>;
    touchedRecordKeys: Record<PendingDraftRecordField, Set<string>>;
    viewId: string;
}

interface SavedViewDraftFilterHistoryEntry {
    filter: string;
    viewId: string;
}
type SavedViewDraftFilterPageState = App.PageState & {
    [savedViewDraftFilterHistoryStateKey]?: SavedViewDraftFilterHistoryEntry;
};

const SAVED_VIEW_QUERY_PARAMETER_FILTER_KEYS: readonly string[] = [
    'boolean-bot',
    'boolean-first',
    'environment',
    'level',
    'project',
    'reference',
    'session',
    'string-stack',
    'status',
    'tag',
    'type',
    'version-version'
];
const savedViewDraftFilterHistoryStateKey = '__exceptionlessSavedViewDraftFilter';

interface OpenedSavedView {
    id: string;
    key: string;
    organizationId: null | string | undefined;
}

export function clearSavedViewQueryParams(queryParams: SavedViewQueryParams, history?: 'push' | 'replace'): void {
    const values: Partial<SavedViewQueryParams> = {
        filter: null
    };

    if (supportsFiltersQueryParam(queryParams)) {
        values.filters = null;
    }

    if (supportsSortQueryParam(queryParams)) {
        values.sort = null;
    }

    if (supportsTimeQueryParam(queryParams)) {
        values.time = null;
    }

    if (supportsSavedQueryParam(queryParams)) {
        values.saved = null;
    }

    if (queryParams.update) {
        queryParams.update(values, {
            history
        });
    } else {
        Object.assign(queryParams, values);
    }
}

export function createSavedViewDraftFilterHistoryEntry(
    viewId: string,
    filter: null | string,
    isDraftGenerated: boolean
): SavedViewDraftFilterHistoryEntry | undefined {
    if (!isDraftGenerated || filter === null) {
        return undefined;
    }

    return {
        filter,
        viewId
    };
}

export function filterDefinitionsEqual(a: null | string | undefined, b: null | string | undefined): boolean {
    return normalizeFilterDefinitions(a) === normalizeFilterDefinitions(b);
}

export function getChangedFilterKeys(initialFilters: IFilter[], currentFilters: IFilter[]): string[] {
    const keys = new SvelteSet([...initialFilters.map((filter) => filter.key), ...currentFilters.map((filter) => filter.key)]);
    return [...keys].filter(
        (key) =>
            serializeFilters(initialFilters.filter((filter) => filter.key === key)) !== serializeFilters(currentFilters.filter((filter) => filter.key === key))
    );
}

export function getComparableSavedViewFilter(
    filter: null | string | undefined,
    filterDefinitions: null | string | undefined,
    defaultFilter: null | string | undefined
): null | string {
    if (filter != null) {
        return getUpgradedSavedViewFilter(filter, filterDefinitions) || null;
    }

    return filterDefinitions ? null : (defaultFilter ?? null);
}

export function getComparableSavedViewFilterDefinitions(
    filterDefinitions: string,
    time: null | string | undefined,
    defaultTime: null | string | undefined
): string {
    return serializeFilters(getSavedViewDefinitionFilters(filterDefinitions, time, defaultTime));
}

export function getComparableSavedViewTime(time: null | string | undefined, defaultTime: null | string | undefined): null | string {
    return time ?? defaultTime ?? null;
}

export function getDraftSortQueryParam(serverSort: null | string, draftSort: null | string): null | string {
    if (draftSort === serverSort) {
        return null;
    }

    return draftSort ?? '';
}

export function getDraftSortValue(
    serverSort: null | string,
    currentSort: null | string,
    initialOverride: undefined | { value: null | string },
    storedDraft: SavedViewDraft | undefined
): null | string {
    if (initialOverride?.value === currentSort) {
        return storedDraft && 'sort' in storedDraft ? (storedDraft.sort ?? null) : serverSort;
    }

    return currentSort;
}

export function getExpressionFilterOverrideKeys(serverFilters: IFilter[], currentFilters: IFilter[], draft: SavedViewDraft | undefined): string[] {
    const draftFilters = applyFilterChanges(serverFilters, draft?.filterChanges);
    const keys = [...serverFilters, ...currentFilters, ...draftFilters]
        .filter((filter) => filter.type !== 'date' && !SAVED_VIEW_QUERY_PARAMETER_FILTER_KEYS.includes(filter.key))
        .map((filter) => filter.key);

    return keys.filter((key, index) => keys.indexOf(key) === index);
}

export function getSavedViewDefinitionFilters(filterDefinitions: string, time: null | string | undefined, defaultTime: null | string | undefined): IFilter[] {
    return applyTimeFilter(deserializeFilters(filterDefinitions), getComparableSavedViewTime(time, defaultTime));
}

export function getSavedViewDraftIdentity(
    view: Pick<SavedView, 'id' | 'organization_id'>,
    userId: null | string | undefined
): SavedViewDraftIdentity | undefined {
    if (!view.organization_id || !userId) {
        return undefined;
    }

    return {
        organizationId: view.organization_id,
        savedViewId: view.id,
        userId
    };
}

export function getSavedViewStateSignature(
    view: Pick<SavedView, 'columns' | 'filter' | 'filter_definitions' | 'show_chart' | 'show_stats' | 'sort' | 'time'>
): string {
    const columns = Object.entries(view.columns ?? {})
        .sort(([left], [right]) => left.localeCompare(right))
        .map(([columnId, settings]) => [
            columnId,
            settings.auto_fill ?? null,
            settings.format ?? null,
            settings.position ?? null,
            settings.visible ?? null,
            settings.width ?? null,
            settings.wrap ?? null
        ]);

    return JSON.stringify({
        columns,
        filter: view.filter ?? null,
        filterDefinitions: view.filter_definitions ?? null,
        showChart: view.show_chart ?? true,
        showStats: view.show_stats ?? true,
        sort: view.sort ?? null,
        time: view.time ?? null
    });
}

export function isSavedViewDraftFilterHistoryEntry(entry: unknown, viewId: string, filter: null | string): boolean {
    if (!entry || typeof entry !== 'object') {
        return false;
    }

    const candidate = entry as Partial<SavedViewDraftFilterHistoryEntry>;
    return candidate.viewId === viewId && candidate.filter === filter;
}

// Views saved before raw OR filters were grouped store the ungrouped filter. Treat it as the grouped one their chips build.
function getUpgradedSavedViewFilter(filter: string, filterDefinitions: null | string | undefined): string {
    if (!filter || !filterDefinitions) {
        return filter;
    }

    const filters = deserializeFilters(filterDefinitions).filter((definition) => definition.type !== 'date');
    return filter === toUngroupedFilter(filters) ? toFilter(filters) : filter;
}

const SAVED_VIEW_OVERRIDE_QUERY_PARAMETERS = [
    'bot',
    'environment',
    'filter',
    'filters',
    'first',
    'level',
    'project',
    'reference',
    'session',
    'sort',
    'stack',
    'status',
    'tag',
    'time',
    'type',
    'version'
] as const;

export function getSavedViewOverrideSignature(url: ReadonlyURL): string {
    return JSON.stringify(SAVED_VIEW_OVERRIDE_QUERY_PARAMETERS.map((parameter) => [parameter, url.searchParams.getAll(parameter)]));
}

export function hasMissingSavedView(options: {
    activeSavedView: SavedView | undefined;
    isLoading: boolean;
    savedViewKey: null | string | undefined;
    savedViews: SavedView[] | undefined;
}): boolean {
    return !!options.savedViewKey && !options.activeSavedView && !!options.savedViews && !options.isLoading;
}

export function hasOpenSavedViewBeenRemoved(
    opened: OpenedSavedView | undefined,
    savedViewKey: null | string | undefined,
    organizationId: null | string | undefined,
    wasRemovedElsewhere: (id: string) => boolean
): boolean {
    return !!opened && opened.key === savedViewKey && opened.organizationId === organizationId && wasRemovedElsewhere(opened.id);
}

export function hasSavedViewAutoFillChange(
    current: AutoFillColumnSelection,
    view: Pick<SavedView, 'columns'>,
    defaultAutoFillColumnId?: string,
    availableColumnIds?: readonly string[]
): boolean {
    const savedSelection = getSavedAutoFillColumnSelection(view, defaultAutoFillColumnId);
    const resolvedSavedSelection = availableColumnIds
        ? resolveAvailableAutoFillColumnSelection(savedSelection, availableColumnIds, defaultAutoFillColumnId)
        : savedSelection;
    return current !== resolvedSavedSelection;
}

export function hasSavedViewColumnChanges(
    current: ColumnVisibilityState | undefined,
    saved: null | Record<string, boolean> | undefined,
    defaultColumnVisibility: ColumnVisibilityState = {}
): boolean {
    return !savedViewColumnsEqual(current, saved, defaultColumnVisibility);
}

export function isSavedViewHydrationPending(
    savedViewKey: null | string | undefined,
    activeSavedViewId: string | undefined,
    hydratedSavedViewId: string | undefined,
    isUnavailable: boolean
): boolean {
    return !!savedViewKey && !isUnavailable && (!activeSavedViewId || activeSavedViewId !== hydratedSavedViewId);
}

export function isSavedViewUnavailable(activeSavedViewId: string | undefined, isMissing: boolean, isError: boolean): boolean {
    return isMissing || (isError && !activeSavedViewId);
}

export function savedViewColumnsEqual(
    a: ColumnVisibilityState | undefined,
    b: null | Record<string, boolean> | undefined,
    defaultColumnVisibility: ColumnVisibilityState = {}
): boolean {
    const normalize = (value: ColumnVisibilityState | null | undefined) =>
        Object.fromEntries(
            Object.entries({
                ...defaultColumnVisibility,
                ...(value ?? {})
            }).filter(([, isVisible]) => !isVisible)
        );
    const aEntries = Object.entries(normalize(a)).sort(([k1], [k2]) => k1.localeCompare(k2));
    const bEntries = Object.entries(normalize(b)).sort(([k1], [k2]) => k1.localeCompare(k2));

    if (aEntries.length !== bEntries.length) {
        return false;
    }

    return aEntries.every(([k, v], i) => {
        const bEntry = bEntries[i];
        return bEntry !== undefined && bEntry[0] === k && bEntry[1] === v;
    });
}

export function setSortQueryParam(queryParams: SavedViewQueryParams, value: null | string, history?: 'push' | 'replace'): void {
    if (supportsSortQueryParam(queryParams)) {
        if (queryParams.update) {
            queryParams.update(
                {
                    sort: value
                },
                {
                    history
                }
            );
        } else {
            queryParams.sort = value;
        }
    }
}

export function setTimeQueryParam(queryParams: SavedViewQueryParams, value: null | string): void {
    if (supportsTimeQueryParam(queryParams)) {
        queryParams.time = value;
    }
}

/** A list that doesn't include a view may just predate it, so it only counts as missing once a newer list agrees. */
export function shouldRecheckMissingSavedView(isMissing: boolean, isFetching: boolean, recheckedKey: string | undefined, key: string): boolean {
    return isMissing && !isFetching && recheckedKey !== key;
}

export function shouldTrackPendingSavedViewDraft(trackerViewId: string, activeViewId: string | undefined, appliedDraftKey: string): boolean {
    return trackerViewId === activeViewId && !appliedDraftKey;
}

export function supportsSortQueryParam(queryParams: SavedViewQueryParams): queryParams is SavedViewQueryParams & { sort: null | string | undefined } {
    return Object.prototype.hasOwnProperty.call(queryParams, 'sort');
}

export function supportsTimeQueryParam(queryParams: SavedViewQueryParams): queryParams is SavedViewQueryParams & { time: null | string | undefined } {
    return Object.prototype.hasOwnProperty.call(queryParams, 'time');
}

export function trackChangedFilterKeys(touchedKeys: Set<string>, previousDefinitions: string, currentDefinitions: string): void {
    for (const key of getChangedFilterKeys(deserializeFilters(previousDefinitions), deserializeFilters(currentDefinitions))) {
        touchedKeys.add(key);
    }
}

export function useSavedViews(options: UseSavedViewsOptions): UseSavedViewsReturn {
    const isEnabled = $derived(!!organization.current);
    let autoFillColumnId = $state<AutoFillColumnSelection>(options.defaultAutoFillColumnId ?? null);
    let columnFormats = $state<ColumnFormats>({});
    let wrappedColumnIds = $state<WrappedColumnIds>([]);
    const currentUserQuery = getMeQuery();

    // Some routes, such as stream, do not declare every saved-view query parameter.
    const supportsSaved = supportsSavedQueryParam(options.queryParams);
    const supportsSort = supportsSortQueryParam(options.queryParams);
    const supportsTime = supportsTimeQueryParam(options.queryParams);

    const savedViewsListQuery = getSavedViewsByViewQuery({
        route: {
            get organizationId() {
                return organization.current;
            },
            get view() {
                return options.view;
            }
        }
    });

    const savedViews = $derived.by(() => {
        const views = savedViewsListQuery.data;
        if (!views || !options.normalizeSavedView) {
            return views;
        }

        return views.map((view) => options.normalizeSavedView!(view));
    });

    // A renamed view stays open under its old URL until the page follows the new one, and when going Back to it.
    const openedSavedViewIds = new SvelteMap<string, string>();
    const activeSavedView = $derived.by(() => {
        const views = savedViews;
        if (!views) {
            return undefined;
        }

        if (options.slug) {
            const openedId = openedSavedViewIds.get(options.slug);
            return views.find((view) => savedViewResolvedSlug(view) === options.slug) ?? views.find((view) => view.id === openedId);
        }

        if (options.queryParams.saved) {
            return views.find((view) => view.id === options.queryParams.saved);
        }

        return undefined;
    });

    function applyColumnState(view: Pick<SavedView, 'columns'> | undefined): void {
        const availableColumnIds = options.getAvailableColumnIds?.() ?? options.getColumnOrder?.() ?? [];

        if (options.setColumnVisibility) {
            options.setColumnVisibility(filterAvailableColumnRecord(getSavedColumnVisibility(view), availableColumnIds));
        }

        if (options.setColumnOrder) {
            options.setColumnOrder(resolveAvailableColumnOrder(getSavedColumnOrder(view), availableColumnIds));
        }

        options.setColumnSizing?.(filterAvailableColumnRecord(getSavedColumnSizing(view), availableColumnIds));
        autoFillColumnId = resolveAvailableAutoFillColumnSelection(
            getSavedAutoFillColumnSelection(view, options.defaultAutoFillColumnId),
            availableColumnIds,
            options.defaultAutoFillColumnId
        );
        columnFormats = filterAvailableColumnRecord(getSavedColumnFormats(view), availableColumnIds);
        wrappedColumnIds = filterAvailableColumnIds(getSavedWrappedColumnIds(view), availableColumnIds);
    }

    function applyDisplayState(view: Pick<SavedView, 'show_chart' | 'show_stats'> | undefined): void {
        options.setShowStats?.(view?.show_stats ?? true);
        options.setShowChart?.(view?.show_chart ?? true);
    }

    function getDraftIdentity(view: SavedView): SavedViewDraftIdentity | undefined {
        return getSavedViewDraftIdentity(view, currentUserQuery.data?.id);
    }

    function isDraftGeneratedFilter(viewId: string, url: ReadonlyURL = page.url, state: App.PageState = page.state): boolean {
        // Shallow history writes persist page state, so the marker survives a reload with its entry.
        const entry = (state as SavedViewDraftFilterPageState)[savedViewDraftFilterHistoryStateKey];
        return isSavedViewDraftFilterHistoryEntry(entry, viewId, url.searchParams.get('filter'));
    }

    async function updateDraftFilterHistoryState(viewId: string, isDraftGenerated: boolean, generation: number): Promise<void> {
        await tick();
        await new Promise<void>((resolve) => setTimeout(resolve, 0));
        await tick();

        if (activeSavedView?.id !== viewId || draftFilterHistoryGeneration !== generation) {
            return;
        }

        await updateShallowHistory({
            replace: true,
            state: (currentState) => {
                const state = {
                    ...currentState
                } as SavedViewDraftFilterPageState;
                const filter = new SvelteURL(window.location.href).searchParams.get('filter');
                const entry = createSavedViewDraftFilterHistoryEntry(viewId, filter, isDraftGenerated);
                if (entry) {
                    state[savedViewDraftFilterHistoryStateKey] = entry;
                } else {
                    delete state[savedViewDraftFilterHistoryStateKey];
                }

                return state;
            }
        });
    }

    function getServerFilters(view: SavedView): IFilter[] {
        if (view.filter_definitions) {
            return getSavedViewDefinitionFilters(view.filter_definitions, view.time, options.defaultTime);
        }

        const filter = getComparableSavedViewFilter(view.filter, view.filter_definitions, options.defaultFilter);
        const filters = getFiltersFromCache(options.filterCacheKey(filter), filter);
        return applyTimeFilter(filters, getComparableSavedViewTime(view.time, options.defaultTime));
    }

    function getExplicitFilterOverrideKeys(
        serverFilters: IFilter[],
        currentFilters: IFilter[],
        draft: SavedViewDraft | undefined,
        url: ReadonlyURL = page.url,
        draftGeneratedFilter = false
    ): string[] {
        const keys: string[] = [];
        const queryParameterKeys = [
            ['bot', 'boolean-bot'],
            ['environment', 'environment'],
            ['first', 'boolean-first'],
            ['level', 'level'],
            ['project', 'project'],
            ['reference', 'reference'],
            ['session', 'session'],
            ['stack', 'string-stack'],
            ['status', 'status'],
            ['tag', 'tag'],
            ['time', 'date-date'],
            ['type', 'type'],
            ['version', 'version-version']
        ] as const;
        const addKey = (key: string) => {
            if (!keys.includes(key)) {
                keys.push(key);
            }
        };

        for (const [parameter, key] of queryParameterKeys) {
            if (url.searchParams.has(parameter)) {
                addKey(key);
            }
        }

        if (url.searchParams.has('filter')) {
            const filter = url.searchParams.get('filter') ?? '';
            const isExplicitFullStateFilter = !draftGeneratedFilter && !supportsTime;
            if (isExplicitFullStateFilter) {
                for (const candidate of [...serverFilters, ...applyFilterChanges(serverFilters, draft?.filterChanges)]) {
                    if (candidate.type !== 'date') {
                        addKey(candidate.key);
                    }
                }
            } else if (!draftGeneratedFilter) {
                for (const key of getExpressionFilterOverrideKeys(serverFilters, currentFilters, draft)) {
                    addKey(key);
                }
            }

            if (filter) {
                if (!draftGeneratedFilter) {
                    for (const override of getFiltersFromCache(options.filterCacheKey(filter), filter)) {
                        addKey(override.key);
                    }
                }
            }
        }

        if (url.searchParams.has('filters')) {
            const definitions = url.searchParams.get('filters');
            if (definitions) {
                try {
                    for (const override of deserializeFilters(definitions)) {
                        addKey(override.key);
                    }
                } catch {
                    // Ignore malformed URL state and let the route's normal parsing handle it.
                }
            }
        }

        return keys;
    }

    function applyDraftState(
        view: SavedView,
        draft: SavedViewDraft | undefined,
        overrideKeys: string[],
        preservePendingSort = false,
        preserveDraftFilterProvenance = false
    ): void {
        const availableColumnIds = options.getAvailableColumnIds?.() ?? options.getColumnOrder?.() ?? [];

        if (options.applyFilters) {
            const serverFilters = getServerFilters(view);
            const draftFilters = applyFilterOrder(applyFilterChanges(serverFilters, draft?.filterChanges), draft?.filterOrder);
            const currentFilters = options.getFilterDefinitions ? deserializeFilters(options.getFilterDefinitions()) : [];
            options.applyFilters(mergeFilterOverrides(draftFilters, currentFilters, overrideKeys), {
                history: 'replace'
            });
            const filterHistoryGeneration = ++draftFilterHistoryGeneration;
            void updateDraftFilterHistoryState(view.id, preserveDraftFilterProvenance, filterHistoryGeneration);
        }

        if (options.setColumnVisibility) {
            options.setColumnVisibility(
                filterAvailableColumnRecord(applyRecordChanges(getSavedColumnVisibility(view), draft?.columnVisibilityChanges), availableColumnIds)
            );
        }

        if (options.setColumnOrder) {
            options.setColumnOrder(resolveAvailableColumnOrder(draft?.columnOrder ?? getSavedColumnOrder(view), availableColumnIds));
        }

        options.setColumnSizing?.(filterAvailableColumnRecord(applyRecordChanges(getSavedColumnSizing(view), draft?.columnSizingChanges), availableColumnIds));
        autoFillColumnId = resolveAvailableAutoFillColumnSelection(
            draft && 'autoFillColumnId' in draft ? draft.autoFillColumnId! : getSavedAutoFillColumnSelection(view, options.defaultAutoFillColumnId),
            availableColumnIds,
            options.defaultAutoFillColumnId
        );
        columnFormats = filterAvailableColumnRecord(applyRecordChanges(getSavedColumnFormats(view), draft?.columnFormatChanges), availableColumnIds);
        wrappedColumnIds = filterAvailableColumnIds(applyWrappedColumnChanges(getSavedWrappedColumnIds(view), draft?.wrappedColumnChanges), availableColumnIds);

        options.setShowStats?.(draft && 'showStats' in draft ? draft.showStats! : (view.show_stats ?? true));
        options.setShowChart?.(draft && 'showChart' in draft ? draft.showChart! : (view.show_chart ?? true));

        if (draft && 'sort' in draft && !page.url.searchParams.has('sort') && !preservePendingSort) {
            setSortQueryParam(options.queryParams, getDraftSortQueryParam(view.sort ?? null, draft.sort ?? null), 'replace');
        }
    }

    function getActiveFilterOverrideKeys(currentFilters: IFilter[]): string[] {
        return getMatchingFilterOverrideKeys(currentFilters, activeFilterOverrideBaselines);
    }

    function getStoredDraft(view: SavedView): SavedViewDraft | undefined {
        const identity = getDraftIdentity(view);
        return identity ? getSavedViewDraft(identity) : undefined;
    }

    function buildSavedViewDraft(
        view: SavedView,
        columnOrderBaseline: ColumnOrderState | undefined = hydratedColumnOrder,
        preserveExplicitFilterOverrides = false
    ): SavedViewDraft | undefined {
        const draft: SavedViewDraft = {
            version: 1
        };
        const storedDraft = preserveExplicitFilterOverrides ? getStoredDraft(view) : undefined;
        const availableColumnIds = options.getAvailableColumnIds?.() ?? options.getColumnOrder?.() ?? [];

        if (options.getFilterDefinitions) {
            const serverFilters = getServerFilters(view);
            let currentFilters = deserializeFilters(options.getFilterDefinitions());
            if (preserveExplicitFilterOverrides) {
                const storedDraftFilters = applyFilterOrder(applyFilterChanges(serverFilters, storedDraft?.filterChanges), storedDraft?.filterOrder);
                currentFilters = mergeFilterOverrides(currentFilters, storedDraftFilters, getActiveFilterOverrideKeys(currentFilters));
            }

            draft.filterChanges = buildFilterChanges(serverFilters, currentFilters);
            const currentOrder = getFilterOrder(currentFilters);
            if (getFilterOrder(applyFilterChanges(serverFilters, draft.filterChanges)).join('\n') !== currentOrder.join('\n')) {
                draft.filterOrder = currentOrder;
            }
        }

        if (options.getColumnVisibility) {
            const serverVisibility = filterAvailableColumnRecord(
                {
                    ...options.defaultColumnVisibility,
                    ...getSavedColumnVisibility(view)
                },
                availableColumnIds
            );
            const currentVisibility = filterAvailableColumnRecord(
                {
                    ...options.defaultColumnVisibility,
                    ...options.getColumnVisibility()
                },
                availableColumnIds
            );
            draft.columnVisibilityChanges = buildRecordChanges(serverVisibility, currentVisibility);
        }

        if (options.getColumnOrder && columnOrderBaseline && !columnOrdersEqual(options.getColumnOrder(), columnOrderBaseline)) {
            draft.columnOrder = [...options.getColumnOrder()];
        }

        if (options.getColumnSizing) {
            draft.columnSizingChanges = buildRecordChanges(
                filterAvailableColumnRecord(getSavedColumnSizing(view), availableColumnIds),
                filterAvailableColumnRecord(normalizeColumnSizing(options.getColumnSizing()), availableColumnIds)
            );
        }

        if (hasSavedViewAutoFillChange(autoFillColumnId, view, options.defaultAutoFillColumnId, availableColumnIds)) {
            draft.autoFillColumnId = autoFillColumnId;
        }

        draft.columnFormatChanges = buildRecordChanges(
            filterAvailableColumnRecord(getSavedColumnFormats(view), availableColumnIds),
            filterAvailableColumnRecord(columnFormats, availableColumnIds)
        );

        draft.wrappedColumnChanges = buildWrappedColumnChanges(
            filterAvailableColumnIds(getSavedWrappedColumnIds(view), availableColumnIds),
            filterAvailableColumnIds(wrappedColumnIds, availableColumnIds)
        );

        if (options.getShowStats && options.getShowStats() !== (view.show_stats ?? true)) {
            draft.showStats = options.getShowStats();
        }

        if (options.getShowChart && options.getShowChart() !== (view.show_chart ?? true)) {
            draft.showChart = options.getShowChart();
        }

        if (supportsSort) {
            const currentSort = options.getSort?.() ?? options.queryParams.sort ?? null;
            const serverSort = view.sort ?? null;
            const sortForDraft = preserveExplicitFilterOverrides ? getDraftSortValue(serverSort, currentSort, activeSortOverride, storedDraft) : currentSort;
            if (sortForDraft !== serverSort) {
                draft.sort = sortForDraft;
            }
        }

        return Object.entries(draft).some(([key, value]) => key !== 'version' && value !== undefined) ? draft : undefined;
    }

    async function captureHydratedColumnOrderAfterStateSettles(viewId: string): Promise<void> {
        await tick();

        if (activeSavedView?.id !== viewId || serverHydratedSavedViewId !== viewId) {
            return;
        }

        hydratedColumnOrder = options.getColumnOrder ? [...options.getColumnOrder()] : undefined;
    }

    async function captureInitialQueryStateAfterStateSettles(viewId: string): Promise<InitialQueryState | undefined> {
        await tick();
        await new Promise<void>((resolve) => setTimeout(resolve, 0));
        await tick();

        if (activeSavedView?.id !== viewId || serverHydratedSavedViewId !== viewId) {
            return undefined;
        }

        return {
            draftGeneratedFilter: isDraftGeneratedFilter(viewId),
            filterDefinitions: options.getFilterDefinitions?.() ?? '[]',
            sort: options.getSort?.() ?? options.queryParams.sort ?? null,
            url: new SvelteURL(page.url.href),
            viewId
        };
    }

    async function initializePendingDraftTrackingAfterStateSettles(view: SavedView): Promise<void> {
        const initialState = await initialQueryStatePromise;
        if (!initialState || initialState.viewId !== view.id || activeSavedView?.id !== view.id || serverHydratedSavedViewId !== view.id) {
            return;
        }

        const columnOrderBaseline = options.getColumnOrder ? resolveSavedViewColumnOrder(view, options.getColumnOrder()) : undefined;
        pendingDraftTracker = {
            columnOrderBaseline,
            previousDraft: buildSavedViewDraft(view, columnOrderBaseline),
            previousFilterDefinitions: initialState.filterDefinitions,
            touchedFields: new SvelteSet(),
            touchedFilterKeys: new SvelteSet(),
            touchedRecordKeys: {
                columnFormatChanges: new SvelteSet(),
                columnSizingChanges: new SvelteSet(),
                columnVisibilityChanges: new SvelteSet(),
                wrappedColumnChanges: new SvelteSet()
            },
            viewId: view.id
        };
    }

    // Hydrate saved view state when a saved view loads. Query params remain URL overrides.
    // lastLoadedViewId prevents re-hydration on background refetches (which would stomp user edits).
    let lastLoadedViewId = '';
    let activeFilterOverrideBaselines = $state<Record<string, string>>({});
    let activeSortOverride = $state<{ value: null | string }>();
    let appliedDraftKey = $state('');
    let pendingDraftKey = '';
    let pendingDraftGeneration = -1;
    let pendingDraftTracker = $state.raw<PendingDraftTracker>();
    let draftFilterHistoryGeneration = 0;
    let draftHydrationGeneration = $state(0);
    let draftPersistenceGeneration = 0;
    let hydratedColumnOrder = $state<ColumnOrderState>();
    let hydratedSavedView = $state<SavedView>();
    let hydratedSavedViewSignature = '';
    let hydratedSavedViewId = $state<string>();
    let initialQueryStatePromise: Promise<InitialQueryState | undefined> = Promise.resolve(undefined);
    let serverHydratedSavedViewId = $state<string>();
    $effect(() => {
        const savedViewKey = options.slug ?? options.queryParams.saved;
        const view = activeSavedView;
        const isLoading = savedViewsListQuery.isLoading;
        const isFetching = savedViewsListQuery.isFetching;
        const views = savedViewsListQuery.data;

        if (!savedViewKey || isLoading || !views) {
            if (!savedViewKey) {
                if (lastLoadedViewId !== '') {
                    applyColumnState(undefined);
                    applyDisplayState(undefined);
                    pendingDraftKey = '';
                    pendingDraftGeneration = -1;
                    pendingDraftTracker = undefined;
                    draftHydrationGeneration++;
                }

                lastLoadedViewId = '';
                activeFilterOverrideBaselines = {};
                activeSortOverride = undefined;
                appliedDraftKey = '';
                hydratedColumnOrder = undefined;
                hydratedSavedView = undefined;
                hydratedSavedViewSignature = '';
                initialQueryStatePromise = Promise.resolve(undefined);
            }

            hydratedSavedViewId = undefined;
            serverHydratedSavedViewId = undefined;
            return;
        }

        if (!view) {
            // Skip while refetching to avoid false-positive clears during cache invalidation
            if (isFetching) {
                return;
            }

            hydratedSavedViewId = undefined;
            serverHydratedSavedViewId = undefined;
            return;
        }

        const viewSignature = getSavedViewStateSignature(view);

        // Keep the last hydrated server content as the local-edit baseline. If a
        // same-ID update matches the current UI, it was saved and becomes the new
        // baseline. Otherwise leave the UI and baseline alone until navigation so
        // remote changes cannot be persisted back as local reverse edits.
        if (view.id === lastLoadedViewId) {
            const resolvedServerColumnOrder = options.getColumnOrder ? resolveSavedViewColumnOrder(view, options.getColumnOrder()) : undefined;
            if (viewSignature !== hydratedSavedViewSignature && untrack(() => buildSavedViewDraft(view, resolvedServerColumnOrder) === undefined)) {
                hydratedColumnOrder = resolvedServerColumnOrder;
                hydratedSavedView = view;
                hydratedSavedViewSignature = viewSignature;
            }

            serverHydratedSavedViewId = view.id;
            return;
        }

        lastLoadedViewId = view.id;
        activeFilterOverrideBaselines = {};
        activeSortOverride = undefined;
        appliedDraftKey = '';
        pendingDraftKey = '';
        pendingDraftGeneration = -1;
        pendingDraftTracker = undefined;
        draftHydrationGeneration++;
        hydratedColumnOrder = undefined;
        hydratedSavedView = view;
        hydratedSavedViewSignature = viewSignature;

        if (view.filter_definitions) {
            try {
                const hydrated = deserializeFilters(view.filter_definitions);
                updateSavedViewFilterCache(options, view, hydrated);
            } catch {
                console.error('Failed to deserialize saved view filter definitions');
            }
        }

        applyColumnState(view);
        applyDisplayState(view);
        hydratedSavedViewId = undefined;
        serverHydratedSavedViewId = view.id;
        initialQueryStatePromise = captureInitialQueryStateAfterStateSettles(view.id);
        void initializePendingDraftTrackingAfterStateSettles(view);
        void captureHydratedColumnOrderAfterStateSettles(view.id);
    });

    $effect(() => {
        const tracker = pendingDraftTracker;
        const view = activeSavedView;
        if (!tracker || !view || !shouldTrackPendingSavedViewDraft(tracker.viewId, view.id, appliedDraftKey)) {
            return;
        }

        const currentDraft = buildSavedViewDraft(view, tracker.columnOrderBaseline);
        const currentFilterDefinitions = options.getFilterDefinitions?.() ?? '[]';
        untrack(() => trackPendingDraftChanges(tracker, currentDraft, currentFilterDefinitions));
    });

    async function applyDraftAfterViewHydrates(viewId: string, identity: SavedViewDraftIdentity, draftKey: string, generation: number): Promise<void> {
        const initialState = await initialQueryStatePromise;

        const view = activeSavedView;
        const currentIdentity = view ? getDraftIdentity(view) : undefined;
        const currentDraftKey = currentIdentity ? `${currentIdentity.userId}:${currentIdentity.organizationId}:${currentIdentity.savedViewId}` : undefined;
        if (!view || view.id !== viewId || serverHydratedSavedViewId !== view.id || currentDraftKey !== draftKey || draftHydrationGeneration !== generation) {
            if (pendingDraftKey === draftKey && pendingDraftGeneration === generation) {
                pendingDraftKey = '';
                pendingDraftGeneration = -1;
            }

            return;
        }

        const tracker = pendingDraftTracker?.viewId === view.id ? pendingDraftTracker : undefined;
        const serverFilters = getServerFilters(view);
        const pendingEdits = hydratedSavedView?.id === view.id ? buildSavedViewDraft(hydratedSavedView, hydratedColumnOrder) : undefined;
        const draft = mergePendingSavedViewDraftEdits(
            getSavedViewDraft(identity),
            pendingEdits,
            tracker ? getPendingDraftTouches(tracker) : undefined,
            serverFilters
        );
        const currentFilters = options.getFilterDefinitions ? deserializeFilters(options.getFilterDefinitions()) : [];
        const matchingInitialState = initialState?.viewId === view.id ? initialState : undefined;
        const initialFilters = matchingInitialState ? deserializeFilters(matchingInitialState.filterDefinitions) : currentFilters;
        const initialUrl = matchingInitialState?.url ?? page.url;
        const draftGeneratedFilter = matchingInitialState?.draftGeneratedFilter ?? isDraftGeneratedFilter(view.id, initialUrl);
        const initialOverrideKeys = getExplicitFilterOverrideKeys(serverFilters, initialFilters, draft, initialUrl, draftGeneratedFilter);
        const pendingOverrideKeys = draftGeneratedFilter ? [] : getChangedFilterKeys(initialFilters, currentFilters);
        const overrideKeys = [...new SvelteSet([...initialOverrideKeys, ...pendingOverrideKeys])];
        activeFilterOverrideBaselines = buildFilterOverrideBaselines(initialFilters, initialOverrideKeys);
        activeSortOverride = initialUrl.searchParams.has('sort')
            ? {
                  value: matchingInitialState?.sort ?? options.getSort?.() ?? options.queryParams.sort ?? null
              }
            : undefined;
        const preservePendingSort =
            matchingInitialState !== undefined && (options.getSort?.() ?? options.queryParams.sort ?? null) !== matchingInitialState.sort;
        hydratedColumnOrder = options.getColumnOrder ? resolveSavedViewColumnOrder(view, options.getColumnOrder()) : undefined;
        hydratedSavedView = view;
        hydratedSavedViewSignature = getSavedViewStateSignature(view);
        appliedDraftKey = draftKey;
        pendingDraftTracker = undefined;
        if (pendingDraftKey === draftKey && pendingDraftGeneration === generation) {
            pendingDraftKey = '';
            pendingDraftGeneration = -1;
        }

        applyDraftState(view, draft, overrideKeys, preservePendingSort, draftGeneratedFilter || !initialUrl.searchParams.has('filter'));

        hydratedSavedViewId = view.id;
    }

    $effect(() => {
        const generation = draftHydrationGeneration;
        const view = activeSavedView;
        if (!view || serverHydratedSavedViewId !== view.id) {
            return;
        }

        const identity = getDraftIdentity(view);
        if (!identity) {
            if (currentUserQuery.isError) {
                hydratedSavedViewId = view.id;
            }

            return;
        }

        const draftKey = `${identity.userId}:${identity.organizationId}:${identity.savedViewId}`;
        if (appliedDraftKey === draftKey || (pendingDraftKey === draftKey && pendingDraftGeneration === generation)) {
            return;
        }

        pendingDraftKey = draftKey;
        pendingDraftGeneration = generation;
        void applyDraftAfterViewHydrates(view.id, identity, draftKey, generation);
    });

    // Detect if current filters or columns differ from the active saved view
    const isModified = $derived.by(() => {
        const view = hydratedSavedView;
        if (!view || activeSavedView?.id !== view.id) {
            return false;
        }
        const availableColumnIds = options.getAvailableColumnIds?.() ?? options.getColumnOrder?.() ?? [];

        const savedViewFilter = getComparableSavedViewFilter(view.filter, view.filter_definitions, options.defaultFilter);
        if ((options.getFilter?.() ?? options.queryParams.filter ?? null) !== savedViewFilter) {
            return true;
        }

        const savedViewTime = getComparableSavedViewTime(view.time, options.defaultTime);
        if (supportsTime && (options.getTime?.() ?? options.queryParams.time ?? null) !== savedViewTime) {
            return true;
        }

        if (supportsSort && (options.getSort?.() ?? options.queryParams.sort ?? null) !== (view.sort ?? null)) {
            return true;
        }

        if (
            options.getFilterDefinitions &&
            view.filter_definitions &&
            !filterDefinitionsEqual(
                options.getFilterDefinitions(),
                getComparableSavedViewFilterDefinitions(view.filter_definitions, view.time, options.defaultTime)
            )
        ) {
            return true;
        }

        if (
            options.getColumnVisibility &&
            hasSavedViewColumnChanges(
                filterAvailableColumnRecord(options.getColumnVisibility(), availableColumnIds),
                filterAvailableColumnRecord(getSavedColumnVisibility(view), availableColumnIds),
                filterAvailableColumnRecord(options.defaultColumnVisibility ?? {}, availableColumnIds)
            )
        ) {
            return true;
        }

        if (options.getColumnOrder && hydratedColumnOrder && !columnOrdersEqual(options.getColumnOrder(), hydratedColumnOrder)) {
            return true;
        }

        if (options.getColumnSizing && !savedViewColumnSizingEqual(options.getColumnSizing(), view, availableColumnIds)) {
            return true;
        }

        if (hasSavedViewAutoFillChange(autoFillColumnId, view, options.defaultAutoFillColumnId, availableColumnIds)) {
            return true;
        }

        if (
            buildRecordChanges(
                filterAvailableColumnRecord(getSavedColumnFormats(view), availableColumnIds),
                filterAvailableColumnRecord(columnFormats, availableColumnIds)
            )
        ) {
            return true;
        }

        if (!savedViewColumnWrappingEqual(wrappedColumnIds, view, availableColumnIds)) {
            return true;
        }

        if (options.getShowStats && options.getShowStats() !== (view.show_stats ?? true)) {
            return true;
        }

        if (options.getShowChart && options.getShowChart() !== (view.show_chart ?? true)) {
            return true;
        }

        return false;
    });

    const currentDraft = $derived.by(() => {
        const view = hydratedSavedView;
        return view && activeSavedView?.id === view.id ? buildSavedViewDraft(view, hydratedColumnOrder, true) : undefined;
    });

    $effect(() => {
        if (!appliedDraftKey) {
            return;
        }

        if (options.getFilterDefinitions) {
            const currentFilters = deserializeFilters(options.getFilterDefinitions());
            const activeKeys = getActiveFilterOverrideKeys(currentFilters);
            const remainingBaselines = Object.fromEntries(Object.entries(activeFilterOverrideBaselines).filter(([key]) => activeKeys.includes(key)));
            if (Object.keys(remainingBaselines).length !== Object.keys(activeFilterOverrideBaselines).length) {
                activeFilterOverrideBaselines = remainingBaselines;
            }
        }

        const currentSort = options.getSort?.() ?? options.queryParams.sort ?? null;
        if (activeSortOverride && currentSort !== activeSortOverride.value) {
            activeSortOverride = undefined;
        }
    });

    async function persistDraftAfterStateSettles(
        viewId: string,
        identity: SavedViewDraftIdentity,
        draftKey: string,
        draft: SavedViewDraft | undefined,
        generation: number
    ): Promise<void> {
        await tick();

        const view = activeSavedView;
        if (!view || view.id !== viewId || hydratedSavedViewId !== view.id || appliedDraftKey !== draftKey || draftPersistenceGeneration !== generation) {
            return;
        }

        if (draft) {
            saveSavedViewDraft(identity, draft);
        } else {
            clearSavedViewDraft(identity);
        }
    }

    $effect(() => {
        const view = activeSavedView;
        if (!view || hydratedSavedViewId !== view.id) {
            return;
        }

        const identity = getDraftIdentity(view);
        const draftKey = identity ? `${identity.userId}:${identity.organizationId}:${identity.savedViewId}` : undefined;
        if (!identity || !draftKey || appliedDraftKey !== draftKey) {
            return;
        }

        // The draft value tracks every persisted field even while isModified remains true.
        void persistDraftAfterStateSettles(view.id, identity, draftKey, currentDraft, draftPersistenceGeneration);
    });

    // The open view can be deleted from elsewhere, such as by Exie or a teammate. That is not a bad link, so return to the
    // page instead of showing not found, which would also take down an Exie conversation that is still answering.
    let openedSavedView = $state.raw<OpenedSavedView>();

    $effect(() => {
        const view = activeSavedView;
        const key = options.slug ?? options.queryParams.saved;
        if (view && key) {
            openedSavedView = {
                id: view.id,
                key,
                organizationId: organization.current
            };
            openedSavedViewIds.set(key, view.id);
        }
    });

    const wasOpenSavedViewRemoved = $derived(
        hasOpenSavedViewBeenRemoved(
            openedSavedView,
            options.slug ?? options.queryParams.saved,
            organization.current,
            (id) =>
                isSavedViewRemoved(id) &&
                !isSavedViewDeleted({
                    id
                } as SavedView)
        )
    );

    const isAbsentFromList = $derived(
        !wasOpenSavedViewRemoved &&
            hasMissingSavedView({
                activeSavedView,
                isLoading: savedViewsListQuery.isLoading,
                savedViewKey: options.slug ?? options.queryParams.saved,
                savedViews
            })
    );
    const savedViewListKey = $derived(`${organization.current}:${options.slug ?? options.queryParams.saved}`);
    let recheckedSavedViewListKey = $state<string>();
    const isMissing = $derived(isAbsentFromList && !savedViewsListQuery.isFetching && recheckedSavedViewListKey === savedViewListKey);

    // Exie can link to a view moments after creating it, before the list on this page has caught up.
    $effect(() => {
        const key = savedViewListKey;
        if (shouldRecheckMissingSavedView(isAbsentFromList, savedViewsListQuery.isFetching, recheckedSavedViewListKey, key)) {
            untrack(() => {
                void savedViewsListQuery.refetch().finally(() => {
                    recheckedSavedViewListKey = key;
                });
            });
        }
    });

    $effect(() => {
        if (wasOpenSavedViewRemoved) {
            untrack(() => {
                toast.info('This view was deleted.');
                // Replace the entry, so going back doesn't return to a view that no longer exists.
                void clearSavedView({
                    replace: true
                });
            });
        }
    });

    function handleLoadView(view: SavedView) {
        if (options.baseHref) {
            goto(savedViewHref(view));
            return;
        }

        options.queryParams.saved = view.id;
    }

    function rehydrateQueryOverrides() {
        const view = activeSavedView;
        if (!view || serverHydratedSavedViewId !== view.id) {
            return;
        }

        initialQueryStatePromise = captureInitialQueryStateAfterStateSettles(view.id);
        hydratedSavedViewId = undefined;
        appliedDraftKey = '';
        pendingDraftKey = '';
        pendingDraftGeneration = -1;
        draftHydrationGeneration++;
    }

    // SvelteKit reports the rendered page's URL as `from`, but shallow writes such as applied
    // draft overrides may have changed the URL the user saw, so compare against that instead.
    let visibleUrlBeforeNavigation: ReadonlyURL | undefined;
    let savedViewIdBeforeNavigation: string | undefined;
    beforeNavigate(({ shallow, type }) => {
        if (shallow && type === 'goto') {
            return;
        }

        visibleUrlBeforeNavigation = getVisibleUrl();
        savedViewIdBeforeNavigation = activeSavedView?.id;
    });

    afterNavigate(({ from, shallow, to, type }) => {
        if (shallow && type === 'goto') {
            return;
        }

        const fromUrl = visibleUrlBeforeNavigation ?? from?.url;
        visibleUrlBeforeNavigation = undefined;
        if (!fromUrl || !to?.url) {
            return;
        }

        // A renamed view has the same ID under its old and new URLs.
        const isSameView = !!activeSavedView && activeSavedView.id === savedViewIdBeforeNavigation;
        if (fromUrl.pathname !== to.url.pathname && !isSameView) {
            return;
        }

        if (supportsSaved && fromUrl.searchParams.get('saved') !== to.url.searchParams.get('saved')) {
            return;
        }

        if (getSavedViewOverrideSignature(fromUrl) !== getSavedViewOverrideSignature(to.url)) {
            rehydrateQueryOverrides();
        }
    });

    function handleResetToSaved() {
        const view = activeSavedView;
        if (!view) {
            return;
        }

        const identity = getDraftIdentity(view);
        if (!identity) {
            return;
        }

        draftPersistenceGeneration++;
        hydratedSavedView = view;
        hydratedSavedViewSignature = getSavedViewStateSignature(view);
        clearSavedViewDraft(identity);

        if (view.filter_definitions) {
            try {
                const hydrated = deserializeFilters(view.filter_definitions);
                updateSavedViewFilterCache(options, view, hydrated);
            } catch {
                console.error('Failed to deserialize saved view filter definitions');
            }
        }

        options.queryParams.filter = null;
        options.queryParams.filters = null;
        setSortQueryParam(options.queryParams, null);
        setTimeQueryParam(options.queryParams, null);
        activeFilterOverrideBaselines = {};
        activeSortOverride = undefined;
        hydratedColumnOrder = undefined;
        applyColumnState(view);
        applyDisplayState(view);
        void captureHydratedColumnOrderAfterStateSettles(view.id);
    }

    function handleSavedViewUpdated(view: SavedView) {
        const normalizedView = options.normalizeSavedView?.(view) ?? view;
        const identity =
            getDraftIdentity(normalizedView) ??
            (normalizedView.organization_id && normalizedView.updated_by_user_id
                ? {
                      organizationId: normalizedView.organization_id,
                      savedViewId: normalizedView.id,
                      userId: normalizedView.updated_by_user_id
                  }
                : undefined);
        if (identity) {
            clearSavedViewDraft(identity);
        }

        if (activeSavedView?.id !== normalizedView.id) {
            return;
        }

        draftPersistenceGeneration++;
        if (identity) {
            appliedDraftKey = `${identity.userId}:${identity.organizationId}:${identity.savedViewId}`;
        }

        activeFilterOverrideBaselines = {};
        activeSortOverride = undefined;
        hydratedColumnOrder = options.getColumnOrder ? resolveSavedViewColumnOrder(normalizedView, options.getColumnOrder()) : undefined;
        hydratedSavedView = normalizedView;
        hydratedSavedViewSignature = getSavedViewStateSignature(normalizedView);
        hydratedSavedViewId = normalizedView.id;
        serverHydratedSavedViewId = normalizedView.id;
    }

    async function clearSavedView(navigation?: { replace: boolean }): Promise<void> {
        clearSavedViewQueryParams(options.queryParams, navigation?.replace ? 'replace' : undefined);
        applyColumnState(undefined);
        applyDisplayState(undefined);

        if (options.baseHref) {
            await goto(options.baseHref, navigation);
        }
    }

    function handleClearSavedView(): Promise<void> {
        return clearSavedView();
    }

    return {
        get activeSavedView() {
            return activeSavedView;
        },
        get autoFillColumnId() {
            return autoFillColumnId;
        },
        get canModifySavedView() {
            return !!currentUserQuery.data?.id;
        },
        get columnFormats() {
            return columnFormats;
        },
        handleClearSavedView,
        handleLoadView,
        handleResetToSaved,
        handleSavedViewUpdated,
        get hydratedSavedViewId() {
            return hydratedSavedViewId;
        },
        get isEnabled() {
            return isEnabled;
        },
        get isError() {
            return savedViewsListQuery.isError;
        },
        get isLoading() {
            return savedViewsListQuery.isLoading;
        },
        get isMissing() {
            return isMissing;
        },
        get isModified() {
            return isModified;
        },
        get savedViews() {
            return savedViews ?? [];
        },
        setAutoFillColumnId(columnId: AutoFillColumnSelection) {
            autoFillColumnId = columnId;
        },
        setColumnFormats(formats: ColumnFormats) {
            columnFormats = formats;
        },
        setWrappedColumnIds(columnIds: WrappedColumnIds) {
            wrappedColumnIds = columnIds.filter((columnId, index) => columnIds.indexOf(columnId) === index);
        },
        get wrappedColumnIds() {
            return wrappedColumnIds;
        }
    };
}

function getPendingDraftTouches(tracker: PendingDraftTracker): PendingSavedViewDraftTouches | undefined {
    const recordKeys = Object.fromEntries(
        Object.entries(tracker.touchedRecordKeys)
            .filter(([, keys]) => keys.size > 0)
            .map(([field, keys]) => [field, [...keys]])
    ) as PendingSavedViewDraftTouches['recordKeys'];
    const touches: PendingSavedViewDraftTouches = {
        ...(tracker.touchedFields.size > 0
            ? {
                  fields: [...tracker.touchedFields]
              }
            : {}),
        ...(tracker.touchedFilterKeys.size > 0
            ? {
                  filterKeys: [...tracker.touchedFilterKeys]
              }
            : {}),
        ...(Object.keys(recordKeys ?? {}).length > 0
            ? {
                  recordKeys
              }
            : {})
    };

    return touches.fields || touches.filterKeys || touches.recordKeys ? touches : undefined;
}

function normalizeFilterDefinitions(value: null | string | undefined): string {
    if (!value) {
        return '[]';
    }

    try {
        const parsed = JSON.parse(value);
        if (!Array.isArray(parsed) || parsed.length === 0) {
            return '[]';
        }

        // Order matters: users arrange chips, and saving stores that arrangement.
        return serializeFilters(deserializeFilters(value));
    } catch {
        return value;
    }
}

function supportsFiltersQueryParam(queryParams: SavedViewQueryParams): queryParams is SavedViewQueryParams & { filters: null | string | undefined } {
    return Object.prototype.hasOwnProperty.call(queryParams, 'filters');
}

function supportsSavedQueryParam(queryParams: SavedViewQueryParams): queryParams is SavedViewQueryParams & { saved: null | string | undefined } {
    return Object.prototype.hasOwnProperty.call(queryParams, 'saved');
}

function trackPendingDraftChanges(tracker: PendingDraftTracker, currentDraft: SavedViewDraft | undefined, currentFilterDefinitions: string): void {
    trackChangedFilterKeys(tracker.touchedFilterKeys, tracker.previousFilterDefinitions, currentFilterDefinitions);
    tracker.previousFilterDefinitions = currentFilterDefinitions;

    for (const field of ['autoFillColumnId', 'columnOrder', 'filterOrder', 'showChart', 'showStats', 'sort'] as const) {
        if (JSON.stringify(tracker.previousDraft?.[field]) !== JSON.stringify(currentDraft?.[field])) {
            tracker.touchedFields.add(field);
        }
    }

    for (const field of ['columnFormatChanges', 'columnSizingChanges', 'columnVisibilityChanges', 'wrappedColumnChanges'] as const) {
        const previous = (tracker.previousDraft?.[field] ?? {}) as Record<string, unknown>;
        const current = (currentDraft?.[field] ?? {}) as Record<string, unknown>;
        for (const key of new SvelteSet([...Object.keys(previous), ...Object.keys(current)])) {
            if (!Object.is(previous[key], current[key])) {
                tracker.touchedRecordKeys[field].add(key);
            }
        }
    }

    tracker.previousDraft = currentDraft;
}

function updateSavedViewFilterCache(options: UseSavedViewsOptions, view: SavedView, filters: IFilter[]): void {
    const currentRouteKey = options.filterCacheKey(view.filter ?? null);
    options.updateFilterCache(currentRouteKey, filters);

    const canonicalHref = savedViewHref(view);
    const queryIndex = canonicalHref.indexOf('?');
    const canonicalPath = queryIndex >= 0 ? canonicalHref.slice(0, queryIndex) : canonicalHref;
    const canonicalRouteKey = buildFilterCacheKey(organization.current, canonicalPath, view.filter ?? null);
    if (canonicalRouteKey !== currentRouteKey) {
        options.updateFilterCache(canonicalRouteKey, filters);
    }
}
