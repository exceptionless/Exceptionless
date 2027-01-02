<script lang="ts">
    import type { ProblemDetails } from '@foundatiofx/fetchclient';

    import FirstOccurrence from '@lucide/svelte/icons/arrow-left-circle';
    import LastOccurrence from '@lucide/svelte/icons/arrow-right-circle';
    import Calendar from '@lucide/svelte/icons/calendar';
    import EventsIcon from '@lucide/svelte/icons/calendar-days';
    import Info from '@lucide/svelte/icons/info';
    import Users from '@lucide/svelte/icons/users';

    import type { AssistantFixResource } from '#features/assistant/controls.svelte.ts';
    import type { RelatedStack, SimilarStack, Stack } from '#features/stacks/models.ts';

    import { type IFilter } from '#comp/faceted-filter/index.ts';
    import DateTime from '#comp/formatters/date-time.svelte';
    import Number from '#comp/formatters/number.svelte';
    import Percentage from '#comp/formatters/percentage.svelte';
    import TimeAgo from '#comp/formatters/time-ago.svelte';
    import Muted from '#comp/typography/muted.svelte';
    import * as ButtonGroup from '#comp/ui/button-group/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Card from '#comp/ui/card/index.ts';
    import { Skeleton } from '#comp/ui/skeleton/index.ts';
    import * as Table from '#comp/ui/table/index.ts';
    import * as Tooltip from '#comp/ui/tooltip/index.ts';
    import AssistantFixButton from '#features/assistant/components/assistant-fix-button.svelte';
    import { assistantPageContext } from '#features/assistant/page-context.svelte.ts';
    import { getProjectCountQuery, getStackCountQuery } from '#features/events/api.svelte.ts';
    import EventsStackChart, { type EventsStackChartPoint } from '#features/events/components/events-stack-chart.svelte';
    import * as EventsFacetedFilter from '#features/events/components/filters/index.ts';
    import { StringFilter } from '#features/events/components/filters/index.ts';
    import { getProjectQuery } from '#features/projects/api.svelte.ts';
    import * as agg from '#features/shared/api/aggregations.ts';
    import TagList from '#features/shared/components/tag-list.svelte';
    import { canKeepLoadedData } from '#features/shared/query-problems.ts';
    import { fillDateSeries } from '#features/shared/utils/charts.ts';
    import { getStackGroupingQuery, getStackQuery } from '#features/stacks/api.svelte.ts';
    import { getDateHistogramTerm } from '#shared/api/api.svelte.ts';

    import MergeStacksDialog from './dialogs/merge-stacks-dialog.svelte';
    import StackGroupingDialog from './dialogs/stack-grouping-dialog.svelte';
    import StackDuplicateHint from './stack-duplicate-hint.svelte';
    import StackLogLevel from './stack-log-level.svelte';
    import StackOptionsDropdownMenu from './stack-options-dropdown-menu.svelte';
    import StackReferences from './stack-references.svelte';
    import StackStatusDropdownMenu from './stack-status-dropdown-menu.svelte';

    interface Props {
        assistantResource?: AssistantFixResource;
        filterChanged: (filter: IFilter) => void;
        id: string | undefined;
        onDeleted?: () => void;
        onError?: (problem: ProblemDetails) => void;
        onLoaded?: (stack: Stack) => void;
        prepareAssistantContext?: () => void;
    }

    let { assistantResource = 'stack', filterChanged, id, onDeleted, onError, onLoaded, prepareAssistantContext }: Props = $props();
    let handledErrorForStackId = $state<string>();
    let notifiedStackId = $state<string>();

    const METRICS_TIME_RANGE = '[now-7d TO now]';

    const stackQuery = getStackQuery({
        route: {
            get id() {
                return id;
            }
        }
    });

    const groupingQuery = getStackGroupingQuery({
        route: {
            get id() {
                return stackQuery.data?.id;
            }
        }
    });

    let isGroupingOpen = $state(false);
    let isMergeOpen = $state(false);
    let stacksToMerge = $state.raw<RelatedStack[]>([]);

    const projectCountQuery = getProjectCountQuery({
        params: {
            aggregations: 'cardinality:user',
            time: METRICS_TIME_RANGE
        },
        route: {
            get projectId() {
                return stackQuery.data?.project_id;
            }
        }
    });

    // TODO: Log Level
    const stack = $derived(stackQuery.data!);

    const projectQuery = getProjectQuery({
        route: {
            get id() {
                return stack?.project_id;
            }
        }
    });

    // TODO: Add stack charts for Occurrences, Average Value, Value Sum
    const stackCountQuery = getStackCountQuery({
        params: {
            aggregations: `date:(${getDateHistogramTerm()} cardinality:user sum:count~1) min:date max:date cardinality:user sum:count~1`,
            time: METRICS_TIME_RANGE
        },
        route: {
            get stackId() {
                return id;
            }
        }
    });

    const eventOccurrences = $derived(agg.sum(stackCountQuery?.data?.aggregations, 'sum_count')?.value ?? 0);
    const totalOccurrences = $derived(stack && stack.total_occurrences > eventOccurrences ? stack.total_occurrences : eventOccurrences);
    const userCount = $derived(agg.sum(stackCountQuery?.data?.aggregations, 'cardinality_user')?.value ?? 0);
    const totalUserCount = $derived(agg.cardinality(projectCountQuery?.data?.aggregations, 'cardinality_user')?.value ?? 0);
    const firstOccurrence = $derived(agg.min<string>(stackCountQuery?.data?.aggregations, 'min_date')?.value ?? stack?.first_occurrence);
    const lastOccurrence = $derived(agg.max<string>(stackCountQuery?.data?.aggregations, 'max_date')?.value ?? stack?.last_occurrence);

    const metricCardClass = 'relative justify-between gap-1! bg-muted/50 py-2! ring-1 ring-border';
    const metricHeaderClass = 'flex flex-row items-center justify-between gap-1.5 px-3 pb-0';
    const metricTitleClass = 'min-w-0 truncate text-xs font-semibold text-muted-foreground';
    const metricIconClass = 'size-3.5 shrink-0 text-muted-foreground';
    const metricValueClass = 'truncate text-lg font-bold tabular-nums sm:text-xl';

    const chartData = $derived(() => {
        const now = new Date();
        const SEVEN_DAYS_IN_MS = 7 * 24 * 60 * 60 * 1000;
        const sevenDaysAgo = new Date(now.getTime() - SEVEN_DAYS_IN_MS);
        const buildZeroFilledSeries = () =>
            fillDateSeries(
                sevenDaysAgo,
                now,
                (date: Date) =>
                    ({
                        date,
                        occurrences: 0
                    }) as EventsStackChartPoint
            );

        const dateHistogramBuckets = agg.dateHistogram(stackCountQuery.data?.aggregations, 'date_date')?.buckets ?? [];
        const recentBuckets = dateHistogramBuckets
            .map(
                (bucket) =>
                    ({
                        date: new Date(bucket.key),
                        occurrences: agg.sum(bucket.aggregations, 'sum_count')?.value ?? 0
                    }) as EventsStackChartPoint
            )
            .filter((bucket) => bucket.date >= sevenDaysAgo);

        if (recentBuckets.length === 0) {
            return buildZeroFilledSeries();
        }

        return recentBuckets;
    });

    $effect(() => {
        if (stack && stack.id !== notifiedStackId) {
            notifiedStackId = stack.id;
            onLoaded?.(stack);
        }
    });

    $effect(() => {
        if (!stackQuery.isError || canKeepLoadedData(stackQuery) || handledErrorForStackId === id) {
            return;
        }

        handledErrorForStackId = id;
        onError?.(stackQuery.error);
    });

    function openMerge(duplicate: SimilarStack): void {
        // Keeping the other stack makes this page show that one before the dialog closes. Merge what the user was shown.
        stacksToMerge = [stack, duplicate];
        isGroupingOpen = false;
        isMergeOpen = true;
    }

    function prepareContext(): void {
        if (prepareAssistantContext) {
            prepareAssistantContext();
        } else if (stack) {
            assistantPageContext.setPageStack(stack);
        }
    }
</script>

{#if stack}
    <Card.Root
        class="bg-background relative overflow-hidden ring-[color-mix(in_oklab,var(--chart-1)_42%,transparent)] before:absolute before:inset-x-0 before:top-0 before:h-1 before:bg-[linear-gradient(90deg,var(--chart-1),var(--chart-2))] before:content-['']"
    >
        <Card.Header>
            <!-- On a phone the title gets its own line, because the buttons leave no room for it. -->
            <Card.Title class="flex flex-row items-center justify-between text-lg font-semibold max-sm:flex-wrap">
                <div class="mb-2 flex w-0 min-w-0 flex-1 flex-col max-sm:min-w-full max-sm:flex-none lg:mb-0">
                    <div class="flex min-w-0 items-center">
                        <span class="block max-w-full min-w-0 truncate" title={stack.title}>{stack.title}</span>
                    </div>
                </div>
                <div class="ml-2 flex shrink-0 items-center gap-2 max-sm:ml-auto">
                    <StackLogLevel {stack} />
                    <AssistantFixButton {prepareContext} resource={assistantResource} />
                    <ButtonGroup.Root data-tour="stack-status">
                        <StackStatusDropdownMenu {stack} />
                        <StackOptionsDropdownMenu {onDeleted} showGrouping={() => (isGroupingOpen = true)} {stack} />
                    </ButtonGroup.Root>
                </div>
            </Card.Title>
        </Card.Header>
        <Card.Content class="space-y-2">
            <div class="grid grid-cols-2 gap-2 lg:grid-cols-4" data-tour="stack-metrics">
                <Card.Root size="sm" class={metricCardClass}>
                    <Card.Header class={metricHeaderClass}>
                        <div class="flex min-w-0 items-center gap-1.5">
                            <Calendar aria-hidden="true" class={metricIconClass} />
                            <Card.Title class={metricTitleClass}>Total Events</Card.Title>
                        </div>
                        <div class="flex shrink-0 items-center gap-1">
                            <Button
                                aria-label="Open events for this stack"
                                onclick={() => filterChanged(new StringFilter('stack', stack.id))}
                                size="icon-xs"
                                title="Open events for this stack"
                                variant="ghost"
                            >
                                <EventsIcon aria-hidden="true" class="size-3.5" />
                            </Button>
                            <Tooltip.Root>
                                <Tooltip.Trigger
                                    class="text-muted-foreground hover:text-foreground focus-visible:ring-ring rounded-sm outline-none focus-visible:ring-2"
                                    aria-label="About total events"
                                >
                                    <Info aria-hidden="true" class="size-3.5" />
                                </Tooltip.Trigger>
                                <Tooltip.Content sideOffset={6}><Number value={totalOccurrences} /> All Time</Tooltip.Content>
                            </Tooltip.Root>
                        </div>
                    </Card.Header>
                    <Card.Content class="px-3">
                        <button
                            aria-label="Open events for this stack"
                            class={metricValueClass}
                            onclick={() => filterChanged(new StringFilter('stack', stack.id))}
                            title="Open events for this stack"
                            type="button"
                        >
                            <Number value={totalOccurrences} />
                        </button>
                    </Card.Content>
                </Card.Root>

                <Card.Root size="sm" class={metricCardClass}>
                    <Card.Header class={metricHeaderClass}>
                        <div class="flex min-w-0 items-center gap-1.5">
                            <Users aria-hidden="true" class={metricIconClass} />
                            <Card.Title class={metricTitleClass}>Users Affected</Card.Title>
                        </div>
                        <Tooltip.Root>
                            <Tooltip.Trigger
                                class="text-muted-foreground hover:text-foreground focus-visible:ring-ring rounded-sm outline-none focus-visible:ring-2"
                                aria-label="About users affected"
                            >
                                <Info aria-hidden="true" class="size-3.5" />
                            </Tooltip.Trigger>
                            <Tooltip.Content sideOffset={6}>
                                {#if totalUserCount > 0}
                                    <Number value={userCount} /> of <Number value={totalUserCount} /> users (<Percentage
                                        percent={(userCount / totalUserCount) * 100.0}
                                    />)
                                {:else}
                                    No users were identified on these events.
                                {/if}
                            </Tooltip.Content>
                        </Tooltip.Root>
                    </Card.Header>
                    <Card.Content class="px-3">
                        <div class={metricValueClass}>
                            <!-- A count reads well for any project size; a share of a large user base rounds to 0%. The tooltip keeps the share. -->
                            <Number value={userCount} />
                        </div>
                    </Card.Content>
                </Card.Root>

                <Card.Root size="sm" class={metricCardClass}>
                    <Card.Header class={metricHeaderClass}>
                        <div class="flex min-w-0 items-center gap-1.5">
                            <FirstOccurrence aria-hidden="true" class={metricIconClass} />
                            <Card.Title class={metricTitleClass}>First</Card.Title>
                        </div>
                        <Tooltip.Root>
                            <Tooltip.Trigger
                                class="text-muted-foreground hover:text-foreground focus-visible:ring-ring rounded-sm outline-none focus-visible:ring-2"
                                aria-label="About first occurrence"
                            >
                                <Info aria-hidden="true" class="size-3.5" />
                            </Tooltip.Trigger>
                            <Tooltip.Content sideOffset={6}>First Occurred On <DateTime value={stack.first_occurrence} /></Tooltip.Content>
                        </Tooltip.Root>
                    </Card.Header>
                    <Card.Content class="px-3">
                        <div class={metricValueClass}>
                            <TimeAgo value={firstOccurrence} />
                        </div>
                    </Card.Content>
                </Card.Root>

                <Card.Root size="sm" class={metricCardClass}>
                    <Card.Header class={metricHeaderClass}>
                        <div class="flex min-w-0 items-center gap-1.5">
                            <LastOccurrence aria-hidden="true" class={metricIconClass} />
                            <Card.Title class={metricTitleClass}>Last</Card.Title>
                        </div>
                        <Tooltip.Root>
                            <Tooltip.Trigger
                                class="text-muted-foreground hover:text-foreground focus-visible:ring-ring rounded-sm outline-none focus-visible:ring-2"
                                aria-label="About last occurrence"
                            >
                                <Info aria-hidden="true" class="size-3.5" />
                            </Tooltip.Trigger>
                            <Tooltip.Content sideOffset={6}>Last Occurred On <DateTime value={lastOccurrence} /></Tooltip.Content>
                        </Tooltip.Root>
                    </Card.Header>
                    <Card.Content class="px-3">
                        <div class={metricValueClass}>
                            <TimeAgo value={lastOccurrence} />
                        </div>
                    </Card.Content>
                </Card.Root>
            </div>

            <!-- Loads after the stack, so it gets a line that is always there. Nothing below may move when it shows up. -->
            <div class="flex h-6 items-center justify-between gap-4">
                <StackDuplicateHint duplicates={groupingQuery.data?.duplicates} onclick={() => (isGroupingOpen = true)} />
                <Muted class="ml-auto shrink-0 text-xs uppercase">Last 7 days</Muted>
            </div>

            <EventsStackChart class="h-12 w-full" data={chartData()} isLoading={stackCountQuery.isLoading} />

            <Table.Root>
                <Table.Body>
                    {#if projectQuery.isSuccess || stack.project_id}
                        <Table.Row class="group">
                            {#if projectQuery.isSuccess}
                                <Table.Head class="w-20 max-w-20 min-w-20 font-semibold whitespace-normal sm:w-40 sm:max-w-40 sm:min-w-40 sm:whitespace-nowrap">
                                    Project
                                </Table.Head>
                                <Table.Cell class="w-4 pr-0">
                                    <EventsFacetedFilter.ProjectTrigger changed={filterChanged} value={[projectQuery.data.id!]} />
                                </Table.Cell>
                                <Table.Cell>{projectQuery.data.name}</Table.Cell>
                            {:else}
                                <Table.Head class="w-20 max-w-20 min-w-20 font-semibold whitespace-normal sm:w-40 sm:max-w-40 sm:min-w-40 sm:whitespace-nowrap">
                                    <Skeleton class="h-6 w-full rounded-full" />
                                </Table.Head>
                                <Table.Cell class="w-4 pr-0"></Table.Cell>
                                <Table.Cell class="flex items-center"><Skeleton class="h-6 w-full rounded-full" /></Table.Cell>
                            {/if}
                        </Table.Row>
                    {/if}
                    <Table.Row>
                        <Table.Head class="w-20 max-w-20 min-w-20 font-semibold whitespace-normal sm:w-36 sm:max-w-36 sm:min-w-36 sm:whitespace-nowrap">
                            Grouped By
                        </Table.Head>
                        <Table.Cell class="w-4 pr-0"></Table.Cell>
                        <Table.Cell class="max-w-0">
                            <div class="flex h-6 items-center gap-2">
                                {#if groupingQuery.data}
                                    <span class="truncate" title={groupingQuery.data.explanation}>{groupingQuery.data.explanation}</span>
                                {:else if groupingQuery.isError}
                                    <Muted>Unable to load</Muted>
                                {:else}
                                    <Skeleton class="h-4 w-full max-w-96" />
                                {/if}
                                <Button class="h-auto shrink-0 p-0" onclick={() => (isGroupingOpen = true)} variant="link">
                                    {#if groupingQuery.data?.merged_stacks.length}
                                        {groupingQuery.data.merged_stacks.length} merged
                                    {:else}
                                        Details
                                    {/if}
                                </Button>
                            </div>
                        </Table.Cell>
                    </Table.Row>
                    {#if stack.tags && stack.tags.length > 0}
                        <Table.Row class="group">
                            <Table.Head class="w-20 max-w-20 min-w-20 font-semibold whitespace-normal sm:w-36 sm:max-w-36 sm:min-w-36 sm:whitespace-nowrap">
                                Tags
                            </Table.Head>
                            <Table.Cell class="w-4 pr-0"></Table.Cell>
                            <Table.Cell class="flex flex-wrap items-center justify-start gap-2 overflow-auto">
                                <TagList onTagClick={(tag) => filterChanged(new EventsFacetedFilter.TagFilter([tag]))} tags={stack.tags} />
                            </Table.Cell>
                        </Table.Row>
                    {/if}
                    {#if (stack.status === 'fixed' || stack.status === 'regressed') && stack.date_fixed}
                        <Table.Row>
                            <Table.Head class="w-20 max-w-20 min-w-20 font-semibold whitespace-normal sm:w-36 sm:max-w-36 sm:min-w-36 sm:whitespace-nowrap">
                                Fixed
                            </Table.Head>
                            <Table.Cell class="w-4 pr-0"></Table.Cell>
                            <Table.Cell>
                                {stack.fixed_in_version && `In ${stack.fixed_in_version} on `}
                                <DateTime value={stack.date_fixed} />
                            </Table.Cell>
                        </Table.Row>
                    {/if}
                    {#if stack.status === 'snoozed' && stack.snooze_until_utc}
                        <Table.Row>
                            <Table.Head class="w-20 max-w-20 min-w-20 font-semibold whitespace-normal sm:w-36 sm:max-w-36 sm:min-w-36 sm:whitespace-nowrap">
                                Snoozed Until
                            </Table.Head>
                            <Table.Cell class="w-4 pr-0"></Table.Cell>
                            <Table.Cell><DateTime value={stack.snooze_until_utc} /></Table.Cell>
                        </Table.Row>
                    {/if}
                    <StackReferences {stack} />
                </Table.Body>
            </Table.Root>
        </Card.Content>
    </Card.Root>
    {#if isGroupingOpen}
        <StackGroupingDialog bind:open={isGroupingOpen} merge={openMerge} {stack} />
    {/if}
    {#if isMergeOpen}
        <MergeStacksDialog bind:open={isMergeOpen} keepId={stacksToMerge[0]?.id} stacks={stacksToMerge} />
    {/if}
{:else}
    <!-- As tall as the card above, so what comes after it stays where it is when the stack loads. -->
    <Card.Root class="bg-background">
        <Card.Header>
            <Card.Title class="flex flex-row items-center justify-between text-lg font-semibold max-sm:flex-wrap">
                <span class="mb-2 flex flex-col max-sm:w-full lg:mb-0">
                    <div class="flex h-7 items-center gap-2">
                        <Skeleton class="h-6 w-8" />
                        <Skeleton class="h-6 w-48" />
                    </div>
                </span>
                <div class="flex items-center space-x-2 max-sm:ml-auto">
                    <Skeleton class="h-8 w-36" />
                    <Skeleton class="h-8 w-8" />
                </div>
            </Card.Title>
        </Card.Header>
        <Card.Content class="space-y-2">
            <div class="grid grid-cols-2 gap-2 lg:grid-cols-4">
                <!-- eslint-disable-next-line @stylistic/object-curly-newline -->
                {#each { length: 4 } as name, index (`${name}-${index}`)}
                    <Card.Root size="sm" class={metricCardClass}>
                        <Card.Header class={metricHeaderClass}>
                            <div class={['flex items-center', index === 0 ? 'h-6' : 'h-5']}><Skeleton class="h-3.5 w-20" /></div>
                        </Card.Header>
                        <Card.Content class="px-3">
                            <div class="flex h-7 items-center"><Skeleton class="h-5 w-12" /></div>
                        </Card.Content>
                    </Card.Root>
                {/each}
            </div>

            <div class="flex h-6 items-center justify-end">
                <Muted class="text-xs uppercase">Last 7 days</Muted>
            </div>

            <Skeleton class="h-12 w-full rounded-md" />

            <Table.Root>
                <Table.Body>
                    {#each ['project', 'grouping'] as row (row)}
                        <Table.Row>
                            <Table.Head class="w-20 sm:w-36"><Skeleton class="h-4 w-full" /></Table.Head>
                            <Table.Cell class="w-4 pr-0"></Table.Cell>
                            <Table.Cell><div class="flex h-6 items-center"><Skeleton class="h-4 w-full max-w-96" /></div></Table.Cell>
                        </Table.Row>
                    {/each}
                </Table.Body>
            </Table.Root>
        </Card.Content>
    </Card.Root>
{/if}
