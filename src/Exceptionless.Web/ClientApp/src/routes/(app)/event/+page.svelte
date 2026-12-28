<script lang="ts">
    import { goto } from '$app/navigation';
    import { resolve } from '$app/paths';
    import { page } from '$app/state';
    import { type ProblemDetails, useFetchClient } from '@foundatiofx/fetchclient';
    import { error } from '@sveltejs/kit';
    import { createTable } from '@tanstack/svelte-table';
    import { useEventListener, watch } from 'runed';
    import { onDestroy, untrack } from 'svelte';
    import { debounce } from 'throttle-debounce';

    import type { EventChart } from '#generated/api.ts';

    import * as DataTable from '#comp/data-table/index.ts';
    import * as FacetedFilter from '#comp/faceted-filter/index.ts';
    import RefreshButton from '#comp/refresh-button.svelte';
    import { H3 } from '#comp/typography/index.ts';
    import { showBillingDialogOnUpgradeProblem } from '#features/billing/upgrade-required.svelte.ts';
    import { getEventChartQuery } from '#features/events/api.svelte.ts';
    import {
        type GetEventsParams,
        getOrganizationCountQuery,
        getOrganizationEventsQuery,
        PERSISTENT_EVENT_DELETE_RECONCILE_EVENT
    } from '#features/events/api.svelte.ts';
    import EventChartSettings from '#features/events/components/event-chart-settings.svelte';
    import EventDetailSheet from '#features/events/components/event-detail-sheet.svelte';
    import EventMeasurementChart from '#features/events/components/event-measurement-chart.svelte';
    import EventsDashboardChart from '#features/events/components/events-dashboard-chart.svelte';
    import EventsStatsDashboard from '#features/events/components/events-stats-dashboard.svelte';
    import {
        applyTimeFilter,
        buildFilterCacheKey,
        deserializeFilters,
        filterChanged,
        filterRemoved,
        getFiltersFromCache,
        getTimeFilter,
        hasSingleTypeFilter,
        mergeFilterOverrides,
        serializeFilters,
        shouldRefreshPersistentEventRemoval,
        TIME_FILTER_KEY,
        toFilter,
        updateFilterCache
    } from '#features/events/components/filters/helpers.svelte.ts';
    import {
        BooleanFilter,
        DateFilter,
        EnvironmentFilter,
        LevelFilter,
        ProjectFilter,
        ReferenceFilter,
        SessionFilter,
        StatusFilter,
        StringFilter,
        TagFilter,
        TypeFilter,
        VersionFilter
    } from '#features/events/components/filters/index.ts';
    import OrganizationDefaultsFacetedFilterBuilder from '#features/events/components/filters/organization-defaults-faceted-filter-builder.svelte';
    import { buildEventDetailsHref, type EventSummaryModel, type SummaryTemplateKeys } from '#features/events/components/summary/index.ts';
    import EventsBulkActionsDropdownMenu from '#features/events/components/table/events-bulk-actions-dropdown-menu.svelte';
    import EventsDataTable from '#features/events/components/table/events-data-table.svelte';
    import { defaultEventColumnVisibility, getColumns } from '#features/events/components/table/options.svelte.ts';
    import InvestigationListTour from '#features/events/components/tours/investigation-list.svelte';
    import { type MeasurementPoint, parseChartParameter } from '#features/events/event-chart.ts';
    import { filterUsesPremiumFeatures } from '#features/events/premium-filter.ts';
    import ExieEmptyState from '#features/onboarding/components/exie-empty-state.svelte';
    import GettingStartedChecklist from '#features/onboarding/components/getting-started-checklist.svelte';
    import { useOrganizationOnboarding } from '#features/onboarding/onboarding-state.svelte.ts';
    import { organization } from '#features/organizations/context.svelte.ts';
    import { premiumPage } from '#features/organizations/premium-page.svelte.ts';
    import SavedViewPicker from '#features/saved-views/components/saved-view-picker.svelte';
    import { applyFilterOrder, getFilterOrder } from '#features/saved-views/saved-view-drafts.ts';
    import { isSavedViewHydrationPending, isSavedViewUnavailable, useSavedViews } from '#features/saved-views/use-saved-views.svelte.ts';
    import { createAllMatchingSelection, getAllMatchingIdentity } from '#features/shared/all-matching-selection.svelte.ts';
    import * as agg from '#features/shared/api/aggregations.ts';
    import { showInvalidQueryProblem } from '#features/shared/query-problems.ts';
    import { createPageSizePreference, getSharedTableOptions, removeTableData, removeTableSelection } from '#features/shared/table.svelte.ts';
    import { fillDateSeries } from '#features/shared/utils/charts.ts';
    import { toDateMathRange } from '#features/shared/utils/datemath.ts';
    import { parseDateMathRange } from '#features/shared/utils/datemath.ts';
    import { StackStatus } from '#features/stacks/models.ts';
    import { ChangeType, type WebSocketMessageValue } from '#features/websockets/models.ts';
    import { DEFAULT_OFFSET, getDateHistogramTerm } from '#shared/api/api.svelte.ts';
    import { createQueryParameters } from '#shared/query-params/index.ts';

    import {
        ALL_TIME_QUERY_VALUE,
        deserializeEnvironmentQueryParam,
        deserializeTimeQueryParam,
        getEventsNavigationOptionsForFilter,
        getListFilterQueryParams,
        LIST_FILTER_QUERY_PARAM_RESET,
        type ListFilterQueryParams,
        redirectToEventsWithFilter,
        serializeTimeQueryParam
    } from '../redirect-to-events.svelte';

    let selectedEventId: null | string = $state(null);

    function handleEventError(problem: ProblemDetails) {
        showBillingDialogOnUpgradeProblem(problem, organization.current);
        selectedEventId = null;
    }

    function rowClick(row: EventSummaryModel<SummaryTemplateKeys>) {
        selectedEventId = row.id;
    }

    function rowHref(row: EventSummaryModel<SummaryTemplateKeys>): string {
        return buildEventDetailsHref(row.id);
    }

    const DEFAULT_TIME_RANGE = '[now-7d TO now]';
    const DEFAULT_FILTER = '(status:open OR status:regressed)';
    const DEFAULT_FILTERS = [new DateFilter('date', DEFAULT_TIME_RANGE), new ProjectFilter([]), new StatusFilter([StackStatus.Open, StackStatus.Regressed])];
    const PAGE_SIZE_PREFERENCE_KEY = 'event-stack-list-page-size';
    const pageSizePreference = createPageSizePreference(PAGE_SIZE_PREFERENCE_KEY);
    const DEFAULT_PARAMS = {
        after: undefined as string | undefined,
        before: undefined as string | undefined,
        bot: undefined as string | undefined,
        environment: undefined as string | undefined,
        filter: undefined as string | undefined,
        first: undefined as string | undefined,
        level: undefined as string | undefined,
        limit: undefined as number | undefined,
        page: undefined as number | undefined,
        project: undefined as string | undefined,
        reference: undefined as string | undefined,
        session: undefined as string | undefined,
        sort: undefined as string | undefined,
        stack: undefined as string | undefined,
        status: undefined as string | undefined,
        tag: undefined as string | undefined,
        time: undefined as string | undefined,
        type: undefined as string | undefined,
        version: undefined as string | undefined
    };

    function filterCacheKey(filter: null | string): string {
        return buildFilterCacheKey(organization.current, page.url.pathname, filter);
    }

    function getEffectiveFilter(): null | string {
        const filter = toFilter(getCurrentFiltersWithoutTime());
        return filter || null;
    }

    function getEffectiveSort(): null | string | undefined {
        if (queryParams.sort != null) {
            return queryParams.sort || undefined;
        }

        return savedViewsState.activeSavedView?.sort ?? undefined;
    }

    function getQueryFilters(params: ListFilterQueryParams = queryParams): FacetedFilter.IFilter[] | null {
        const filters: FacetedFilter.IFilter[] = [];

        if (params.project) {
            filters.push(new ProjectFilter(splitQueryParam(params.project)));
        }

        if (params.stack) {
            filters.push(new StringFilter('stack', params.stack));
        }

        const bot = parseBooleanQueryParam(params.bot);
        if (bot !== undefined) {
            filters.push(new BooleanFilter('bot', bot));
        }

        const first = parseBooleanQueryParam(params.first);
        if (first !== undefined) {
            filters.push(new BooleanFilter('first', first));
        }

        if (params.environment) {
            filters.push(new EnvironmentFilter(deserializeEnvironmentQueryParam(params.environment)));
        }

        if (params.level) {
            filters.push(new LevelFilter(splitQueryParam(params.level) as never[]));
        }

        if (params.reference) {
            filters.push(new ReferenceFilter(params.reference));
        }

        if (params.session) {
            filters.push(new SessionFilter(params.session));
        }

        if (params.status) {
            filters.push(new StatusFilter(splitQueryParam(params.status) as never[]));
        }

        if (params.tag) {
            filters.push(new TagFilter(splitQueryParam(params.tag) as never[]));
        }

        if (params.type) {
            filters.push(new TypeFilter(splitQueryParam(params.type) as never[]));
        }

        if (params.version) {
            filters.push(new VersionFilter('version', params.version));
        }

        return filters.length > 0 ? filters : null;
    }

    function getQueryTime(params: ListFilterQueryParams = queryParams): null | string {
        if (params.time != null) {
            if (params.time === ALL_TIME_QUERY_VALUE) {
                return null;
            }

            return params.time ? deserializeTimeQueryParam(params.time) : null;
        }

        return savedViewsState.activeSavedView?.time ?? DEFAULT_TIME_RANGE;
    }

    function parseBooleanQueryParam(value: null | string | undefined): boolean | undefined {
        if (value === 'true') {
            return true;
        }

        if (value === 'false') {
            return false;
        }

        return undefined;
    }

    function splitQueryParam(value: string): string[] {
        return value
            .split(',')
            .map((item) => item.trim())
            .filter((item) => item);
    }

    updateFilterCache(filterCacheKey(DEFAULT_FILTER), DEFAULT_FILTERS);
    const queryParams = createQueryParameters({
        defaults: DEFAULT_PARAMS,
        history: 'push',
        schema: {
            after: 'string',
            before: 'string',
            bot: 'string',
            chart: 'string',
            environment: 'string',
            filter: 'string',
            first: 'string',
            level: 'string',
            limit: 'number',
            page: 'number',
            project: 'string',
            reference: 'string',
            session: 'string',
            sort: 'string',
            stack: 'string',
            status: 'string',
            tag: 'string',
            time: 'string',
            type: 'string',
            version: 'string'
        }
    });

    const VIEW = 'events';
    let showStats = $state(true);
    let showChart = $state(true);
    let savedChart = $state<EventChart | null>(null);
    const chartOverride = $derived(parseChartParameter(queryParams.chart));
    const chart = $derived(chartOverride === undefined ? savedChart : chartOverride);
    const savedViewsState = useSavedViews({
        applyFilters: (draftFilters, options) => {
            updateFilters(draftFilters, {
                clearPagination: false,
                history: options?.history
            });
            filters = draftFilters;
        },
        baseHref: resolve('/(app)/event'),
        defaultAutoFillColumnId: 'summary',
        defaultColumnVisibility: defaultEventColumnVisibility,
        defaultFilter: DEFAULT_FILTER,
        defaultTime: DEFAULT_TIME_RANGE,
        filterCacheKey,
        getAvailableColumnIds: () =>
            table
                .getAllFlatColumns()
                .filter((column) => column.columns.length === 0)
                .map((column) => column.id),
        getChart: () => chart,
        getColumnOrder: () => table.store.state.columnOrder,
        getColumnSizing: () => table.store.state.columnSizing,
        getColumnVisibility: () => table.store.state.columnVisibility,
        getFilter: getEffectiveFilter,
        getFilterDefinitions: () => serializeFilters(filters ?? []),
        getShowChart: () => showChart,
        getShowStats: () => showStats,
        getSort: getEffectiveSort,
        getTime: getQueryTime,
        queryParams,
        setChart: (value) => (savedChart = value),
        setColumnOrder: (v) => table.setColumnOrder(v),
        setColumnSizing: (v) => table.setColumnSizing(v),
        setColumnVisibility: (v) => table.setColumnVisibility(v),
        setShowChart: (v) => (showChart = v),
        setShowStats: (v) => (showStats = v),
        get slug() {
            return page.params.slug;
        },
        updateFilterCache,
        view: VIEW
    });
    const pageTitle = $derived(savedViewsState.activeSavedView?.name ?? 'Events');
    // Keep queries disabled until saved-view state and its URL overrides have both settled.
    let normalizedSavedViewId = $state<string>();
    const isSavedViewRoutePending = $derived(
        isSavedViewHydrationPending(
            page.params.slug,
            savedViewsState.activeSavedView?.id,
            normalizedSavedViewId,
            isSavedViewUnavailable(savedViewsState.activeSavedView?.id, savedViewsState.isMissing, savedViewsState.isError)
        )
    );

    $effect(() => {
        document.title = `${pageTitle} - Exceptionless`;
    });

    function throwSavedViewNotFound(): never {
        throw error(404, `The saved Events view "${page.params.slug}" could not be found.`);
    }

    // NOTE: This might be applying query string parameters when redirecting away.
    watch(
        () => organization.current,
        (_currentOrganizationId, previousOrganizationId) => {
            if (previousOrganizationId === undefined) {
                return;
            }

            updateFilterCache(filterCacheKey(DEFAULT_FILTER), DEFAULT_FILTERS);
            queryParams.update(DEFAULT_PARAMS);
            reset();
        },
        {
            lazy: true
        }
    );

    function getCurrentFilters(params: ListFilterQueryParams = queryParams): FacetedFilter.IFilter[] {
        return applyTimeFilter(getCurrentFiltersInViewOrder(params), getQueryTime(params));
    }

    /** Filters from the saved view and URL, keeping the time filter where the saved view put it. */
    function getCurrentFiltersInViewOrder(params: ListFilterQueryParams = queryParams): FacetedFilter.IFilter[] {
        const savedViewFilters = getSavedViewFilters();
        const queryFilters = getQueryFilters(params) ?? [];
        const expressionFilters =
            params.filter != null ? getFiltersFromCache(filterCacheKey(params.filter), params.filter).filter((filter) => filter.type !== 'date') : [];

        if (savedViewFilters) {
            const overrideFilters = [...expressionFilters, ...queryFilters];
            return mergeFilterOverrides(
                savedViewFilters.filter((filter) => filter.type !== 'date' || filter.key === TIME_FILTER_KEY),
                overrideFilters,
                [...overrideFilters.map((filter) => filter.key), ...getQueryFilterRemovalKeys(savedViewFilters, params)]
            );
        }

        if (expressionFilters.length > 0 || queryFilters.length > 0) {
            return [...expressionFilters, ...queryFilters];
        }

        const filter = savedViewsState.activeSavedView?.filter ?? DEFAULT_FILTER;
        return getFiltersFromCache(filterCacheKey(filter), filter).filter((filter) => filter.type !== 'date');
    }

    function getCurrentFiltersWithoutTime(params: ListFilterQueryParams = queryParams): FacetedFilter.IFilter[] {
        return getCurrentFiltersInViewOrder(params).filter((filter) => filter.key !== TIME_FILTER_KEY);
    }

    function getQueryFilterRemovalKeys(savedViewFilters: FacetedFilter.IFilter[], params: ListFilterQueryParams = queryParams): string[] {
        const removedKeys: string[] = [];

        if (params.bot === '') {
            removedKeys.push('boolean-bot');
        }

        if (params.first === '') {
            removedKeys.push('boolean-first');
        }

        if (params.filter === '') {
            removedKeys.push(...savedViewFilters.filter((filter) => filter.type !== 'date' && !isQueryParamFilter(filter)).map((filter) => filter.key));
        }

        if (params.environment === '') {
            removedKeys.push('environment');
        }

        if (params.level === '') {
            removedKeys.push('level');
        }

        if (params.project === '') {
            removedKeys.push('project');
        }

        if (params.reference === '') {
            removedKeys.push('reference');
        }

        if (params.session === '') {
            removedKeys.push('session');
        }

        if (params.stack === '') {
            removedKeys.push('string-stack');
        }

        if (params.status === '') {
            removedKeys.push('status');
        }

        if (params.tag === '') {
            removedKeys.push('tag');
        }

        if (params.type === '') {
            removedKeys.push('type');
        }

        if (params.version === '') {
            removedKeys.push('version-version');
        }

        return removedKeys;
    }

    function getSavedViewFilters(): FacetedFilter.IFilter[] | null {
        const savedView = savedViewsState.activeSavedView;
        if (!savedView?.filter_definitions) {
            return null;
        }

        return deserializeFilters(savedView.filter_definitions);
    }

    let filters = $state(getCurrentFilters());
    let isInternalFilterUpdate = false;
    let keepSelectionOnInternalFilterUpdate = false;
    watch(
        [() => page.url.pathname, () => getListFilterQueryParams(queryParams), () => savedViewsState.activeSavedView],
        ([pathname, currentQueryParams, activeSavedView], [previousPathname, previousQueryParams, previousSavedView]) => {
            const savedViewChanged = pathname !== previousPathname || activeSavedView?.id !== previousSavedView?.id;
            const queryChanged = JSON.stringify(currentQueryParams) !== JSON.stringify(previousQueryParams);
            const keepSelection = isInternalFilterUpdate && keepSelectionOnInternalFilterUpdate && !savedViewChanged;
            keepSelectionOnInternalFilterUpdate = false;
            if ((savedViewChanged || queryChanged) && !keepSelection) {
                table.resetRowSelection();
            }

            if (isInternalFilterUpdate && !savedViewChanged) {
                isInternalFilterUpdate = false;
                return;
            }

            isInternalFilterUpdate = false;
            filters = keepChipOrder(getCurrentFilters(currentQueryParams), savedViewChanged);
        },
        {
            lazy: true
        }
    );

    function handleResetToSaved(): void {
        isInternalFilterUpdate = false;
        table.resetRowSelection();
        queryParams.update(LIST_FILTER_QUERY_PARAM_RESET);
        savedViewsState.handleResetToSaved();
        filters = getCurrentFilters();
    }

    /** URL changes within the same view rebuild filters from the saved definition, so keep the user's chip order. */
    function keepChipOrder(rebuilt: FacetedFilter.IFilter[], savedViewChanged: boolean): FacetedFilter.IFilter[] {
        return savedViewChanged ? rebuilt : applyFilterOrder(rebuilt, getFilterOrder(filters ?? []));
    }

    async function onFilterChanged(addedOrUpdated: FacetedFilter.IFilter): Promise<void> {
        const navigationOptions = getEventsNavigationOptionsForFilter(addedOrUpdated);
        if (navigationOptions) {
            selectedEventId = null;
            await redirectToEventsWithFilter(organization.current, addedOrUpdated, navigationOptions);
            return;
        }

        const isNew = !filters?.some((f) => f.id === addedOrUpdated.id);
        const updatedFilters = filterChanged(filters ?? [], addedOrUpdated);
        updateFilters(updatedFilters);
        if (isNew) {
            filters = updatedFilters;
        }

        selectedEventId = null;
    }

    function onFilterRemoved(removed?: FacetedFilter.IFilter): void {
        const updatedFilters = filterRemoved(filters ?? [], removed);
        updateFilters(updatedFilters);
        filters = updatedFilters;
    }

    function onFiltersReordered(reordered: FacetedFilter.IFilter[]): void {
        // Only the chip order changed, so the results are the same: keep the page, the selection and the history entry.
        const previousIdentity = allMatching.identity;
        updateFilters(reordered, {
            clearPagination: false,
            clearSelection: false,
            history: 'replace'
        });
        filters = reordered;
        allMatching.keep(previousIdentity);
    }

    function updateFilters(
        updatedFilters: FacetedFilter.IFilter[],
        options: { clearPagination?: boolean; clearSelection?: boolean; history?: 'push' | 'replace' } = {}
    ): void {
        const shouldClearPagination = options.clearPagination ?? true;
        const filter = toFilter(updatedFilters.filter((f) => f.type !== 'date'));
        const expressionFilters = updatedFilters.filter((f) => f.type !== 'date' && !isQueryParamFilter(f));
        const filterParam = toFilter(expressionFilters);
        const time = (getTimeFilter(updatedFilters)?.value as string | undefined) ?? null;
        const baseTime = savedViewsState.activeSavedView?.time ?? DEFAULT_TIME_RANGE;
        const baseFilter = savedViewsState.activeSavedView?.filter ?? DEFAULT_FILTER;
        const savedViewFilters = getSavedViewFilters();
        const baseQueryFilterParams = getQueryFilterParams(savedViewFilters ?? []);
        const queryFilterParams = getQueryFilterParamDeltas(getQueryFilterParams(updatedFilters), baseQueryFilterParams);
        const baseExpressionFilterParam = savedViewFilters ? toFilter(savedViewFilters.filter((f) => f.type !== 'date' && !isQueryParamFilter(f))) : baseFilter;

        const newFilterParam = filterParam === baseExpressionFilterParam ? null : filterParam || (savedViewFilters && baseExpressionFilterParam ? '' : null);
        const newTimeParam = time === baseTime ? null : time ? serializeTimeQueryParam(time) : ALL_TIME_QUERY_VALUE;
        const urlQueryWillChange =
            newFilterParam !== queryParams.filter ||
            newTimeParam !== queryParams.time ||
            queryFilterParams.bot !== queryParams.bot ||
            queryFilterParams.first !== queryParams.first ||
            queryFilterParams.environment !== queryParams.environment ||
            queryFilterParams.level !== queryParams.level ||
            queryFilterParams.project !== queryParams.project ||
            queryFilterParams.reference !== queryParams.reference ||
            queryFilterParams.session !== queryParams.session ||
            queryFilterParams.stack !== queryParams.stack ||
            queryFilterParams.status !== queryParams.status ||
            queryFilterParams.tag !== queryParams.tag ||
            queryFilterParams.type !== queryParams.type ||
            queryFilterParams.version !== queryParams.version;
        const effectiveQueryWillChange = (filter || null) !== getEffectiveFilter() || time !== getQueryTime();
        const shouldClearPaginationForFilter = shouldClearPagination && effectiveQueryWillChange;
        const paginationWillChange = shouldClearPaginationForFilter && (queryParams.after != null || queryParams.before != null || queryParams.page != null);

        if (effectiveQueryWillChange && (options.clearSelection ?? true)) {
            table.resetRowSelection();
        }

        updateFilterCache(filterCacheKey(filter), updatedFilters);

        // Only skip the watch when the URL will actually change from our update.
        // If the URL doesn't change, the watch won't fire and the flag would stay stale.
        if (paginationWillChange || urlQueryWillChange) {
            isInternalFilterUpdate = true;
            keepSelectionOnInternalFilterUpdate = !(options.clearSelection ?? true);
        }

        queryParams.update(
            {
                after: shouldClearPaginationForFilter ? null : queryParams.after,
                before: shouldClearPaginationForFilter ? null : queryParams.before,
                bot: queryFilterParams.bot,
                environment: queryFilterParams.environment,
                filter: newFilterParam,
                first: queryFilterParams.first,
                level: queryFilterParams.level,
                page: shouldClearPaginationForFilter ? null : queryParams.page,
                project: queryFilterParams.project,
                reference: queryFilterParams.reference,
                session: queryFilterParams.session,
                stack: queryFilterParams.stack,
                status: queryFilterParams.status,
                tag: queryFilterParams.tag,
                time: newTimeParam,
                type: queryFilterParams.type,
                version: queryFilterParams.version
            },
            {
                history: options.history
            }
        );
    }

    $effect(() => {
        const activeSavedViewId = savedViewsState.activeSavedView?.id;
        if (!activeSavedViewId || activeSavedViewId !== savedViewsState.hydratedSavedViewId) {
            normalizedSavedViewId = undefined;
            return;
        }

        untrack(() => {
            updateFilters(getCurrentFilters(getListFilterQueryParams(queryParams)), {
                clearPagination: false,
                history: 'replace'
            });
        });
        normalizedSavedViewId = activeSavedViewId;
    });

    function getPageSize(): number {
        return queryParams.limit ?? pageSizePreference.current;
    }

    function getQueryFilterParamDeltas(currentParams: ReturnType<typeof getQueryFilterParams>, baseParams: ReturnType<typeof getQueryFilterParams>) {
        const getDelta = (currentValue: null | string, baseValue: null | string): null | string => {
            if (currentValue === baseValue) {
                return null;
            }

            return currentValue ?? (baseValue ? '' : null);
        };

        return {
            bot: getDelta(currentParams.bot, baseParams.bot),
            environment: getDelta(currentParams.environment, baseParams.environment),
            first: getDelta(currentParams.first, baseParams.first),
            level: getDelta(currentParams.level, baseParams.level),
            project: getDelta(currentParams.project, baseParams.project),
            reference: getDelta(currentParams.reference, baseParams.reference),
            session: getDelta(currentParams.session, baseParams.session),
            stack: getDelta(currentParams.stack, baseParams.stack),
            status: getDelta(currentParams.status, baseParams.status),
            tag: getDelta(currentParams.tag, baseParams.tag),
            type: getDelta(currentParams.type, baseParams.type),
            version: getDelta(currentParams.version, baseParams.version)
        };
    }

    function getQueryFilterParams(filters: FacetedFilter.IFilter[]) {
        const botFilter = filters.find((f): f is BooleanFilter => f instanceof BooleanFilter && f.term === 'bot');
        const firstFilter = filters.find((f): f is BooleanFilter => f instanceof BooleanFilter && f.term === 'first');
        const environmentFilter = filters.find((filter): filter is EnvironmentFilter => filter.type === 'environment');
        const levelFilter = filters.find((f): f is LevelFilter => f.type === 'level');
        const projectFilter = filters.find((f): f is ProjectFilter => f.type === 'project');
        const referenceFilter = filters.find((f): f is ReferenceFilter => f.type === 'reference');
        const sessionFilter = filters.find((f): f is SessionFilter => f.type === 'session');
        const stackFilter = filters.find((f): f is StringFilter => f.type === 'string' && f.key === 'string-stack');
        const statusFilter = filters.find((f): f is StatusFilter => f.type === 'status');
        const tagFilter = filters.find((f): f is TagFilter => f.type === 'tag');
        const typeFilter = filters.find((f): f is TypeFilter => f.type === 'type');
        const versionFilter = filters.find((f): f is VersionFilter => f instanceof VersionFilter && f.term === 'version');

        return {
            bot: botFilter?.value === undefined ? null : String(botFilter.value),
            environment: environmentFilter?.value.length ? JSON.stringify(environmentFilter.value) : null,
            first: firstFilter?.value === undefined ? null : String(firstFilter.value),
            level: levelFilter?.value.length ? levelFilter.value.join(',') : null,
            project: projectFilter?.value.length ? projectFilter.value.join(',') : null,
            reference: referenceFilter?.value?.trim() ? referenceFilter.value : null,
            session: sessionFilter?.value?.trim() ? sessionFilter.value : null,
            stack: stackFilter?.value?.trim() ? stackFilter.value : null,
            status: statusFilter?.value.length ? statusFilter.value.join(',') : null,
            tag: tagFilter?.value.length ? tagFilter.value.join(',') : null,
            type: typeFilter?.value.length ? typeFilter.value.join(',') : null,
            version: versionFilter?.value?.trim() ? versionFilter.value : null
        };
    }

    function isQueryParamFilter(filter: FacetedFilter.IFilter): boolean {
        if (filter.type === 'string' && filter.key === 'string-stack') {
            return true;
        }

        if (filter.type === 'boolean' && filter instanceof BooleanFilter && (filter.term === 'bot' || filter.term === 'first') && filter.value !== undefined) {
            return true;
        }

        if (filter.type === 'version' && filter instanceof VersionFilter && filter.term !== 'version') {
            return false;
        }

        return ['environment', 'level', 'project', 'reference', 'session', 'status', 'tag', 'type', 'version'].includes(filter.type);
    }

    function setPageSize(value: number): void {
        pageSizePreference.current = value;
        queryParams.limit = null;
    }

    $effect(() => {
        if (queryParams.limit === pageSizePreference.current) {
            queryParams.limit = null;
        }
    });

    const eventsQueryParameters: GetEventsParams = $state({
        get after() {
            return queryParams.after ?? undefined;
        },
        set after(value) {
            queryParams.after = value ?? null;
        },
        get before() {
            return queryParams.before ?? undefined;
        },
        set before(value) {
            queryParams.before = value ?? null;
        },
        get filter() {
            return getEffectiveFilter()!;
        },
        set filter(value) {
            queryParams.filter = value;
        },
        get limit() {
            return getPageSize();
        },
        set limit(value) {
            setPageSize(value);
        },
        mode: 'summary',
        offset: DEFAULT_OFFSET,
        get page() {
            return queryParams.page ?? undefined;
        },
        set page(value) {
            queryParams.page = value ?? null;
        },
        get sort() {
            return getEffectiveSort() ?? undefined;
        },
        set sort(value) {
            const baseSort = savedViewsState.activeSavedView?.sort ?? undefined;
            queryParams.sort = value === baseSort ? null : (value ?? null);
        },
        get time() {
            return getQueryTime() ?? undefined;
        },
        set time(value) {
            queryParams.time = value ? serializeTimeQueryParam(value) : ALL_TIME_QUERY_VALUE;
        }
    });

    $effect(() => {
        premiumPage.current = filterUsesPremiumFeatures(eventsQueryParameters.filter, 'event') ? 'search' : undefined;
    });

    const client = useFetchClient();
    const eventsQuery = getOrganizationEventsQuery({
        enabled: () => !isSavedViewRoutePending,
        get params() {
            const { page: ignoredPage, ...params } = {
                ...eventsQueryParameters,
                include: !eventsQueryParameters.after && !eventsQueryParameters.before ? ('total' as const) : undefined
            };
            void ignoredPage;

            return params;
        },
        route: {
            get organizationId() {
                return organization.current;
            }
        }
    });

    const table = createTable(
        getSharedTableOptions<EventSummaryModel<SummaryTemplateKeys>>({
            columnPersistenceKey: 'events-column-visibility',
            get columns() {
                return getColumns<EventSummaryModel<SummaryTemplateKeys>>(eventsQueryParameters.mode, {
                    onEnvironmentClick: (environment) => onFilterChanged(new EnvironmentFilter([environment])),
                    onTagClick: (tag) => onFilterChanged(new TagFilter([tag])),
                    showType: !hasSingleTypeFilter(eventsQueryParameters.filter)
                });
            },
            defaultColumnVisibility: defaultEventColumnVisibility,
            enableColumnResizing: true,
            paginationStrategy: 'cursor',
            get queryData() {
                return eventsQuery.data?.data ?? [];
            },
            get queryMeta() {
                return eventsQuery.data?.meta;
            },
            get queryParameters() {
                return eventsQueryParameters;
            }
        })
    );

    // Gmail-style "select everything matching the filter". It belongs to the query it was made for, so a different
    // filter, time range, project or saved view drops it.
    const allMatching = createAllMatchingSelection(
        () =>
            getAllMatchingIdentity({
                filter: eventsQueryParameters.filter,
                organizationId: organization.current,
                savedViewId: savedViewsState.activeSavedView?.id,
                time: eventsQueryParameters.time
            }),
        async () => {
            const result = await matchingTotalQuery.refetch();
            return result.data?.meta.total as number | undefined;
        }
    );
    const pageRowCount = $derived(table.getRowModel().rows.length);
    const isPageSelected = $derived(pageRowCount > 0 && table.getIsAllRowsSelected());
    const selectedRowCount = $derived(table.getSelectedRowModel().rows.length);

    // The same request the list makes, asking only for the total, so the count always agrees with the list.
    const matchingTotalQuery = getOrganizationEventsQuery({
        enabled: () => !isSavedViewRoutePending && isPageSelected,
        get params() {
            return {
                filter: eventsQueryParameters.filter,
                include: 'total' as const,
                limit: 1,
                mode: 'summary' as const,
                offset: DEFAULT_OFFSET,
                time: eventsQueryParameters.time
            };
        },
        route: {
            get organizationId() {
                return organization.current;
            }
        }
    });
    const totalMatching = $derived((matchingTotalQuery.data?.meta.total ?? eventsQuery.data?.meta.total) as number | undefined);
    const allMatchingTarget = $derived.by(() => {
        const selection = allMatching.active;
        if (!selection || !organization.current) {
            return undefined;
        }

        return {
            count: selection.count,
            filter: eventsQueryParameters.filter ?? '',
            offset: DEFAULT_OFFSET,
            organizationId: organization.current,
            time: eventsQueryParameters.time
        };
    });

    $effect(() => {
        if (!allMatching.active || !isPageSelected) {
            untrack(() => allMatching.clear());
        }
    });

    async function handleRefresh() {
        table.resetRowSelection();
        await Promise.all([
            eventsQuery.refetch(),
            ...(showChart && chart ? [measurementQuery.refetch()] : []),
            ...(showStats || (showChart && !chart) ? [chartDataQuery.refetch()] : [])
        ]);
    }

    async function reconcileTotalPages() {
        if (!organization.current || isSavedViewRoutePending) {
            return;
        }

        const organizationId = organization.current;
        const requestParameters = {
            ...eventsQueryParameters
        };
        const requestIdentity = JSON.stringify([organizationId, requestParameters]);
        if (!requestParameters.after && !requestParameters.before) {
            return;
        }

        const totalParams = {
            ...requestParameters,
            include: 'total' as const,
            limit: 1
        };
        delete totalParams.after;
        delete totalParams.before;
        delete totalParams.page;

        const totalResponse = await client.getJSON<EventSummaryModel<SummaryTemplateKeys>[]>(`organizations/${organizationId}/events`, {
            params: totalParams
        });
        if (
            requestIdentity !==
            JSON.stringify([
                organization.current,
                {
                    ...eventsQueryParameters
                }
            ])
        ) {
            return;
        }

        const total = totalResponse.meta.total as number | undefined;
        const totalPages = total == null ? undefined : Math.ceil(total / (requestParameters.limit ?? 20));
        if (totalPages != null && table.store.state.pagination.pageIndex >= totalPages) {
            table.firstPage();
        }
    }

    function reset() {
        table.resetRowSelection();
        table.setPageIndex(0);
    }

    function selectAllMatching() {
        if (totalMatching === undefined) {
            return;
        }

        allMatching.select(totalMatching);
    }

    let reconcileTotalRequested = false;
    const debouncedRefetch = debounce(1500, async () => {
        const shouldReconcileTotal = reconcileTotalRequested;
        reconcileTotalRequested = false;
        const result = await eventsQuery.refetch();
        if (shouldReconcileTotal && result.isSuccess) {
            await reconcileTotalPages();
        }
    });
    function scheduleRefetch(reconcileTotal: boolean = false) {
        reconcileTotalRequested ||= reconcileTotal;
        debouncedRefetch();
    }

    onDestroy(() => {
        debouncedRefetch.cancel();
    });

    function onPersistentEventChanged(message: WebSocketMessageValue<'PersistentEventChanged'>) {
        let removedFromTable = false;
        if (message.id && message.change_type === ChangeType.Removed) {
            removeTableSelection(table, message.id);

            removedFromTable = removeTableData(table, (doc: EventSummaryModel<SummaryTemplateKeys>) => doc.id === message.id);
        }

        if (message.change_type === ChangeType.Removed) {
            // Reconcile rows and cursor metadata after the asynchronous delete completes. The debounce also gives
            // Elasticsearch time to make the removal visible to the list query, including when a matching removal
            // is not on the visible page.
            if (
                shouldRefreshPersistentEventRemoval(
                    removedFromTable,
                    filters,
                    queryParams.filter,
                    message.organization_id,
                    message.project_id,
                    message.stack_id,
                    message.id
                )
            ) {
                scheduleRefetch(true);
            }

            return;
        }

        // Added and saved events are refreshed by the bounded active-query interval. Refetching here would bypass
        // staleTime and make sustained production notifications drive an unbounded request/render loop.
    }

    useEventListener(document, PERSISTENT_EVENT_DELETE_RECONCILE_EVENT, () => scheduleRefetch(true));
    useEventListener(document, 'PersistentEventChanged', (event) => onPersistentEventChanged((event as CustomEvent).detail));

    let lastEmptyResponseAt = 0;
    $effect(() => {
        const dataUpdatedAt = eventsQuery.dataUpdatedAt;
        if (
            eventsQuery.isPlaceholderData ||
            dataUpdatedAt === lastEmptyResponseAt ||
            eventsQuery.data?.data?.length !== 0 ||
            table.store.state.pagination.pageIndex === 0
        ) {
            return;
        }

        lastEmptyResponseAt = dataUpdatedAt;
        untrack(() => table.previousPage());
    });

    let lastErrorAt = 0;
    $effect(() => {
        const errorUpdatedAt = eventsQuery.errorUpdatedAt;
        if (!eventsQuery.error || errorUpdatedAt === lastErrorAt) {
            return;
        }

        lastErrorAt = errorUpdatedAt;
        untrack(
            () =>
                showBillingDialogOnUpgradeProblem(eventsQuery.error, organization.current, async () => {
                    await eventsQuery.refetch();
                }) || showInvalidQueryProblem(eventsQuery.error)
        );
    });

    const measurementQuery = getEventChartQuery({
        get body() {
            return chart
                ? {
                      chart,
                      filter: eventsQueryParameters.filter,
                      offset: DEFAULT_OFFSET,
                      time: eventsQueryParameters.time
                  }
                : undefined;
        },
        get enabled() {
            return showChart && !isSavedViewRoutePending;
        },
        get organizationId() {
            return organization.current;
        }
    });

    async function selectChartPoint(point: MeasurementPoint, series: string) {
        if (point.event_id) {
            await goto(
                resolve('/(app)/event/[eventId=objectid]', {
                    eventId: point.event_id
                })
            );
            return;
        }
        const clauses = [eventsQueryParameters.filter].filter(Boolean);
        if (chart?.group_by) {
            const field = chart.group_by === 'source' ? 'source.keyword' : chart.group_by;
            clauses.push(`${field}:${JSON.stringify(series)}`);
        }

        if (chart?.measurement) {
            clauses.push(`measurements:(measurements.name:${JSON.stringify(chart.measurement)} AND measurements.unit:${JSON.stringify(chart.unit)})`);
        }
        const end = new Date(point.date.getTime() + (measurementQuery.data?.interval_milliseconds ?? 1000) - 1);
        queryParams.update({
            after: null,
            before: null,
            filter: clauses.map((clause) => `(${clause})`).join(' AND '),
            page: null,
            time: toDateMathRange(point.date, end)
        });
    }

    const chartDataQuery = getOrganizationCountQuery({
        enabled: () => !isSavedViewRoutePending,
        params: {
            get aggregations() {
                return `date:(${getDateHistogramTerm()} cardinality:stack sum:count~1) cardinality:stack terms:(first @include:true) sum:count~1`;
            },
            get filter() {
                return eventsQueryParameters.filter;
            },
            get time() {
                return eventsQueryParameters.time;
            }
        },
        route: {
            get organizationId() {
                return organization.current;
            }
        }
    });

    const chartData = $derived(() => {
        const timeRange = parseDateMathRange(getQueryTime() || undefined);
        const buildZeroFilledSeries = () =>
            fillDateSeries(timeRange.start, timeRange.end, (date: Date) => ({
                date,
                events: 0,
                stacks: 0
            }));

        if (!chartDataQuery.data?.aggregations) {
            return buildZeroFilledSeries();
        }

        const dateHistogramBuckets = agg.dateHistogram(chartDataQuery.data.aggregations, 'date_date')?.buckets ?? [];
        if (dateHistogramBuckets.length === 0) {
            return buildZeroFilledSeries();
        }

        return dateHistogramBuckets.map((bucket) => ({
            date: new Date(bucket.key),
            events: agg.sum(bucket.aggregations, 'sum_count')?.value ?? 0,
            stacks: agg.cardinality(bucket.aggregations, 'cardinality_stack')?.value ?? 0
        }));
    });

    const stats = $derived.by(() => {
        const aggregations = chartDataQuery.data?.aggregations;
        const timeRange = parseDateMathRange(getQueryTime() || undefined);
        const totalEvents = agg.sum(aggregations, 'sum_count')?.value ?? chartDataQuery.data?.total ?? 0;
        const totalStacks = agg.cardinality(aggregations, 'cardinality_stack')?.value ?? 0;
        const newStacks = agg.terms<boolean>(aggregations, 'terms_first')?.buckets[0]?.total ?? 0;
        const hours = Math.max((timeRange.end.getTime() - timeRange.start.getTime()) / 3_600_000, 1);

        return {
            eventsPerHour: totalEvents / hours,
            newStacks,
            totalEvents,
            totalStacks
        };
    });

    function onRangeSelect(start: Date, end: Date) {
        onFilterChanged(new DateFilter('date', toDateMathRange(start, end)));
    }

    const onboarding = useOrganizationOnboarding(() => organization.current);
</script>

{#if savedViewsState.isMissing}
    {throwSavedViewNotFound()}
{/if}

<div class="flex flex-col">
    <div class="mb-4 flex flex-wrap items-start gap-2">
        <H3 class="my-0 max-w-full shrink-0 wrap-anywhere">{pageTitle}</H3>
        <div class="order-3 flex w-full flex-wrap items-start gap-1.5 md:order-none md:w-auto md:min-w-min md:flex-1" data-tour="event-filters">
            <FacetedFilter.Root changed={onFilterChanged} {filters} remove={onFilterRemoved} reorder={onFiltersReordered} time={getQueryTime()}>
                <OrganizationDefaultsFacetedFilterBuilder />
            </FacetedFilter.Root>
        </div>
        <div class="ml-auto flex shrink-0 items-start gap-2">
            {#if savedViewsState.isEnabled}
                <SavedViewPicker
                    activeSavedView={savedViewsState.activeSavedView}
                    autoFillColumnId={savedViewsState.autoFillColumnId}
                    canModifySavedView={savedViewsState.canModifySavedView}
                    columnOrder={table.store.state.columnOrder}
                    columnSizing={table.store.state.columnSizing}
                    columnVisibility={table.store.state.columnVisibility}
                    defaultAutoFillColumnId="summary"
                    filters={filters ?? []}
                    isModified={savedViewsState.isModified}
                    onLoadView={savedViewsState.handleLoadView}
                    onClearSavedView={savedViewsState.handleClearSavedView}
                    onResetToSaved={() => {
                        queryParams.chart = null;
                        handleResetToSaved();
                    }}
                    onSavedViewUpdated={(view) => {
                        savedViewsState.handleSavedViewUpdated(view);
                        if (savedViewsState.activeSavedView?.id === view.id) {
                            savedChart = view.chart ?? null;
                            queryParams.chart = null;
                        }
                    }}
                    savedViews={savedViewsState.savedViews}
                    setAutoFillColumnId={savedViewsState.setAutoFillColumnId}
                    setWrappedColumnIds={savedViewsState.setWrappedColumnIds}
                    {chart}
                    {showChart}
                    {showStats}
                    setShowChart={(v) => (showChart = v)}
                    setShowStats={(v) => (showStats = v)}
                    sort={getEffectiveSort() ?? undefined}
                    {table}
                    time={getQueryTime() ?? undefined}
                    view={VIEW}
                    wrappedColumnIds={savedViewsState.wrappedColumnIds}
                />
            {/if}
            <EventChartSettings
                {chart}
                filter={eventsQueryParameters.filter}
                time={eventsQueryParameters.time}
                onApply={(value) => {
                    queryParams.chart = JSON.stringify(value);
                    showChart = true;
                }}
            />
            <RefreshButton onRefresh={handleRefresh} isRefreshing={eventsQuery.isFetching} size="icon-lg" title="Refresh results" />
        </div>
    </div>

    <div class="flex flex-col gap-y-4">
        <GettingStartedChecklist />

        {#if onboarding.isAwaitingFirstEvent}
            <div data-tour="event-list">
                <ExieEmptyState
                    continueSetupHref={onboarding.continueSetupHref}
                    sampleProject={onboarding.firstProject
                        ? {
                              id: onboarding.firstProject.id,
                              name: onboarding.firstProject.name
                          }
                        : undefined}
                />
            </div>
        {:else}
            {#if showStats}
                <EventsStatsDashboard
                    eventsPerHour={stats.eventsPerHour}
                    isLoading={isSavedViewRoutePending || (chartDataQuery.isLoading && !chartDataQuery.isSuccess)}
                    newStacks={stats.newStacks}
                    totalEvents={stats.totalEvents}
                    totalStacks={stats.totalStacks}
                />
            {/if}

            {#if showChart && chart}
                {#if measurementQuery.error}
                    <p role="alert" class="text-destructive text-sm">{measurementQuery.error.title ?? 'Unable to load chart.'}</p>
                {:else}
                    <EventMeasurementChart
                        {chart}
                        result={measurementQuery.data}
                        isLoading={isSavedViewRoutePending || measurementQuery.isLoading}
                        onSelect={selectChartPoint}
                    />
                {/if}
            {:else if showChart}
                <EventsDashboardChart
                    data={chartData()}
                    isLoading={isSavedViewRoutePending || (chartDataQuery.isLoading && !chartDataQuery.isSuccess)}
                    {onRangeSelect}
                />
            {/if}

            <div data-tour="event-list">
                <EventsDataTable
                    autoFillColumnId={savedViewsState.autoFillColumnId}
                    bind:limit={eventsQueryParameters.limit!}
                    isLoading={isSavedViewRoutePending || eventsQuery.isFetching}
                    onAutoFillColumnResized={() => savedViewsState.setAutoFillColumnId(null)}
                    {rowClick}
                    {rowHref}
                    {table}
                    wrappedColumnIds={savedViewsState.wrappedColumnIds}
                >
                    {#snippet footerChildren()}
                        <div class="flex min-w-0 flex-1 items-center gap-3">
                            <EventsBulkActionsDropdownMenu
                                allMatching={allMatchingTarget}
                                allMatchingStackCount={stats.totalStacks || undefined}
                                onAllMatchingStarted={() => allMatching.clear()}
                                {table}
                            />
                            <DataTable.BulkSelection
                                allMatchingCount={allMatching.active?.count}
                                {isPageSelected}
                                noun="event"
                                onClear={() => {
                                    allMatching.clear();
                                    table.resetRowSelection();
                                }}
                                onSelectAllMatching={selectAllMatching}
                                pageCount={pageRowCount}
                                selectedCount={selectedRowCount}
                                {totalMatching}
                            />
                        </div>

                        <!-- On narrow screens the toolbar switches to the selection while anything is selected, so it fits on one line. -->
                        <DataTable.Pager
                            bind:value={eventsQueryParameters.limit!}
                            class={selectedRowCount > 0 || allMatching.active ? 'max-sm:hidden' : undefined}
                            {table}
                            variant="floating"
                        />
                    {/snippet}
                </EventsDataTable>
            </div>
        {/if}
    </div>
</div>

<EventDetailSheet
    bind:eventId={selectedEventId}
    filterChanged={onFilterChanged}
    onClose={() => {
        selectedEventId = null;
    }}
    onError={handleEventError}
/>

<InvestigationListTour
    firstErrorId={isSavedViewRoutePending ? undefined : table.getRowModel().rows.find((row) => row.original.type === 'error')?.original.id}
    isLoading={eventsQuery.isFetching || isSavedViewRoutePending}
    onOpenError={(eventId) => {
        selectedEventId = eventId;
    }}
/>
