<script module lang="ts">
    import type { RowData } from '@tanstack/svelte-table';

    type TData = RowData;
</script>

<script generics="TData extends RowData" lang="ts">
    import type { StockFeatures, Table } from '@tanstack/svelte-table';

    import ChevronDown from '@lucide/svelte/icons/chevron-down';
    import ChevronUp from '@lucide/svelte/icons/chevron-up';
    import GripVertical from '@lucide/svelte/icons/grip-vertical';
    import Plus from '@lucide/svelte/icons/plus';
    import RotateCcw from '@lucide/svelte/icons/rotate-ccw';
    import Search from '@lucide/svelte/icons/search';
    import X from '@lucide/svelte/icons/x';

    import { Muted } from '#comp/typography/index.ts';
    import { Badge } from '#comp/ui/badge/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import { Checkbox } from '#comp/ui/checkbox/index.ts';
    import * as Dialog from '#comp/ui/dialog/index.ts';
    import * as InputGroup from '#comp/ui/input-group/index.ts';
    import { Label } from '#comp/ui/label/index.ts';
    import * as RadioGroup from '#comp/ui/radio-group/index.ts';
    import * as Select from '#comp/ui/select/index.ts';
    import { Separator } from '#comp/ui/separator/index.ts';
    import { supportsColumnDateFormat, supportsColumnWrapping } from '#features/shared/components/data-table/column-meta.ts';
    import { DATE_FORMATS, type DateFormat, formatCompactDateTime, formatFullDateTime, parseDateFormat } from '#shared/dates.ts';

    import type { AutoFillColumnSelection, ColumnFormats, WrappedColumnIds } from '../column-settings';

    interface Props {
        autoFillColumnId: AutoFillColumnSelection;
        columnFormats: ColumnFormats;
        defaultAutoFillColumnId?: string;
        open: boolean;
        setAutoFillColumnId: (columnId: AutoFillColumnSelection) => void;
        setColumnFormats: (columnFormats: ColumnFormats) => void;
        setWrappedColumnIds: (columnIds: WrappedColumnIds) => void;
        table: Table<StockFeatures, TData>;
        wrappedColumnIds: WrappedColumnIds;
    }

    let {
        autoFillColumnId,
        columnFormats,
        defaultAutoFillColumnId,
        open = $bindable(),
        setAutoFillColumnId,
        setColumnFormats,
        setWrappedColumnIds,
        table,
        wrappedColumnIds
    }: Props = $props();

    let draggedColumnId = $state<null | string>(null);
    let search = $state('');

    const AUTO_FILL_NONE_VALUE = '__none__';

    const now = new Date();
    const dateFormatOptions: Record<DateFormat, { example: string; label: string }> = {
        auto: {
            example: 'Relative, then the date after 30 minutes',
            label: 'Auto'
        },
        date_time: {
            example: formatCompactDateTime(now, now),
            label: 'Date & time'
        },
        full: {
            example: formatFullDateTime(now),
            label: 'Full'
        },
        relative: {
            example: '3 hours ago',
            label: 'Relative'
        }
    };

    const allColumns = $derived(table.getAllLeafColumns().filter((column) => column.id !== 'select'));
    const visibleColumns = $derived(allColumns.filter((column) => column.getIsVisible()));
    const availableColumns = $derived(allColumns.filter((column) => column.getCanHide() && !column.getIsVisible()));
    const normalizedSearch = $derived(search.trim().toLowerCase());
    const filteredAvailableColumns = $derived(
        normalizedSearch.length === 0 ? availableColumns : availableColumns.filter((column) => getColumnLabel(column).toLowerCase().includes(normalizedSearch))
    );

    function addColumn(column: (typeof allColumns)[number]): void {
        column.toggleVisibility(true);
    }

    function applyColumnOrder(columnIds: string[]): void {
        const hiddenIds = allColumns.filter((c) => !c.getIsVisible()).map((c) => c.id);
        table.setColumnOrder(['select', ...columnIds, ...hiddenIds]);
    }

    function canRemoveColumn(column: (typeof allColumns)[number]): boolean {
        return column.getCanHide() && visibleColumns.length > 1;
    }

    function getColumnLabel(column: (typeof allColumns)[number]): string {
        if (typeof column.columnDef.header === 'string') {
            return column.columnDef.header;
        }

        return column.id.replace(/[_-]/g, ' ').replace(/\w\S*/g, (word) => word.charAt(0).toUpperCase() + word.slice(1).toLowerCase());
    }

    function handleAutoFillValueChange(value: string): void {
        selectAutoFillColumn(value === AUTO_FILL_NONE_VALUE ? null : value);
    }

    function handleDragEnd(): void {
        draggedColumnId = null;
    }

    function handleDragOver(event: DragEvent, targetColumnId: string): void {
        event.preventDefault();
        if (event.dataTransfer) {
            event.dataTransfer.dropEffect = 'move';
        }

        if (draggedColumnId && draggedColumnId !== targetColumnId) {
            const columnIds = visibleColumns.map((c) => c.id);
            const fromIndex = columnIds.indexOf(draggedColumnId);
            const toIndex = columnIds.indexOf(targetColumnId);
            if (fromIndex === -1 || toIndex === -1) {
                return;
            }

            const [moved] = columnIds.splice(fromIndex, 1);
            if (moved) {
                columnIds.splice(toIndex, 0, moved);
                applyColumnOrder(columnIds);
            }
        }
    }

    function handleDragStart(event: DragEvent, columnId: string): void {
        draggedColumnId = columnId;
        if (event.dataTransfer) {
            event.dataTransfer.effectAllowed = 'move';
            event.dataTransfer.setData('text/plain', columnId);
        }
    }

    function moveColumnDown(columnId: string): void {
        const columnIds = visibleColumns.map((c) => c.id);
        const index = columnIds.indexOf(columnId);
        if (index === -1 || index >= columnIds.length - 1) {
            return;
        }

        const temp = columnIds[index]!;
        columnIds[index] = columnIds[index + 1]!;
        columnIds[index + 1] = temp;
        applyColumnOrder(columnIds);
    }

    function moveColumnUp(columnId: string): void {
        const columnIds = visibleColumns.map((c) => c.id);
        const index = columnIds.indexOf(columnId);
        if (index <= 0) {
            return;
        }

        const temp = columnIds[index]!;
        columnIds[index] = columnIds[index - 1]!;
        columnIds[index - 1] = temp;
        applyColumnOrder(columnIds);
    }

    function removeColumn(column: (typeof allColumns)[number]): void {
        if (visibleColumns.length > 1) {
            if (column.id === autoFillColumnId) {
                selectAutoFillColumn(null);
            }

            column.toggleVisibility(false);
        }
    }

    function resetColumns(): void {
        table.resetColumnVisibility();
        table.resetColumnOrder();
        table.resetColumnSizing();
        if (defaultAutoFillColumnId) {
            setAutoFillColumnId(defaultAutoFillColumnId);
        } else {
            setAutoFillColumnId(null);
        }
        setColumnFormats({});
        setWrappedColumnIds([]);
        search = '';
    }

    function selectAutoFillColumn(columnId: AutoFillColumnSelection): void {
        if (columnId) {
            table.setColumnSizing((current) => {
                const next = {
                    ...current
                };
                delete next[columnId];
                return next;
            });
        }

        setAutoFillColumnId(columnId);
    }

    function setColumnDateFormat(columnId: string, value: string): void {
        const formats = {
            ...columnFormats
        };
        const format = parseDateFormat(value);
        if (format === 'relative') {
            delete formats[columnId];
        } else {
            formats[columnId] = format;
        }

        setColumnFormats(formats);
    }

    function setColumnWrapped(columnId: string, wrapped: boolean): void {
        if (wrapped) {
            if (!wrappedColumnIds.includes(columnId)) {
                setWrappedColumnIds([...wrappedColumnIds, columnId]);
            }

            return;
        }

        setWrappedColumnIds(wrappedColumnIds.filter((id) => id !== columnId));
    }
</script>

<Dialog.Root bind:open>
    <Dialog.Content
        class="max-h-[calc(100dvh-2rem)] gap-0 overflow-hidden p-0 sm:max-w-5xl"
        preventScroll={false}
        overlayClass="bg-black/35 supports-backdrop-filter:backdrop-blur-sm"
    >
        <Dialog.Header class="border-b px-6 py-5 pr-14">
            <Dialog.Title>Column Picker</Dialog.Title>
            <Dialog.Description>Select, reorder, wrap text, format dates, and choose which column fills the available table width.</Dialog.Description>
        </Dialog.Header>

        <div class="grid min-h-0 gap-0 lg:grid-cols-[minmax(0,1fr)_5rem_minmax(0,1fr)]">
            <section class="flex min-h-0 flex-col gap-4 px-6 py-5" aria-labelledby="available-columns-heading">
                <InputGroup.Root class="h-10">
                    <InputGroup.Addon>
                        <Search aria-hidden="true" />
                    </InputGroup.Addon>
                    <InputGroup.Input aria-label="Search available columns" bind:value={search} class="text-sm" placeholder="Search columns..." type="search" />
                </InputGroup.Root>

                <div class="flex items-start justify-between gap-3">
                    <div class="flex flex-col gap-1">
                        <div class="flex items-center gap-2">
                            <h3 id="available-columns-heading" class="text-sm font-semibold">Available Columns</h3>
                            <Badge variant="secondary">{availableColumns.length}</Badge>
                        </div>
                        <p class="text-muted-foreground text-sm">Add optional columns to the table.</p>
                    </div>
                </div>

                <div class="border-input bg-muted/20 rounded-lg border p-2">
                    <div class="flex max-h-[19rem] flex-col gap-1.5 overflow-y-auto pr-1" role="list" aria-label="Available columns">
                        {#if availableColumns.length === 0}
                            <p class="text-muted-foreground py-12 text-center text-sm">All columns are visible</p>
                        {:else if filteredAvailableColumns.length === 0}
                            <p class="text-muted-foreground py-12 text-center text-sm">No columns match your search</p>
                        {:else}
                            {#each filteredAvailableColumns as column (column.id)}
                                <div role="listitem">
                                    <Button
                                        variant="ghost"
                                        class="bg-background hover:bg-muted/70 h-11 w-full justify-start gap-3 rounded-lg border px-3 text-sm font-normal shadow-xs transition-colors"
                                        onclick={() => addColumn(column)}
                                        aria-label={`Add ${getColumnLabel(column)} column`}
                                    >
                                        <span class="min-w-0 flex-1 truncate text-left font-medium">{getColumnLabel(column)}</span>
                                        <Plus class="shrink-0" aria-hidden="true" />
                                    </Button>
                                </div>
                            {/each}
                        {/if}
                    </div>
                </div>
            </section>

            <div class="bg-muted/30 hidden items-center justify-center border-x lg:flex" aria-hidden="true">
                <div class="flex flex-col gap-3">
                    <div class="border-input bg-background text-muted-foreground flex size-9 items-center justify-center rounded-lg border">
                        <Plus class="size-4" />
                    </div>
                    <div class="border-input bg-background text-muted-foreground flex size-9 items-center justify-center rounded-lg border">
                        <X class="size-4" />
                    </div>
                </div>
            </div>

            <Separator class="lg:hidden" />

            <section class="flex min-h-0 flex-col gap-4 px-6 py-5" aria-labelledby="selected-columns-heading">
                <div class="flex items-start justify-between gap-3">
                    <div class="flex flex-col gap-1">
                        <div class="flex items-center gap-2">
                            <h3 id="selected-columns-heading" class="text-sm font-semibold">Selected Columns</h3>
                            <Badge variant="secondary">{visibleColumns.length}</Badge>
                        </div>
                        <p class="text-muted-foreground text-sm">
                            Drag to reorder, wrap text, format dates, or mark one column to auto fill the available width.
                        </p>
                    </div>
                </div>

                <div class="border-input bg-muted/20 rounded-lg border p-2">
                    <RadioGroup.Root
                        aria-label="Auto-fill column"
                        class="flex max-h-[22.75rem] flex-col gap-1.5 overflow-y-auto pr-1"
                        onValueChange={handleAutoFillValueChange}
                        value={autoFillColumnId ?? AUTO_FILL_NONE_VALUE}
                    >
                        <Label
                            class="bg-background hover:bg-muted/70 flex min-h-11 cursor-pointer items-center gap-3 rounded-lg border px-3 text-sm font-normal shadow-xs transition-colors"
                            for="auto-fill-column-none"
                        >
                            <RadioGroup.Item aria-label="No auto-fill column" id="auto-fill-column-none" value={AUTO_FILL_NONE_VALUE} />
                            <span class="font-medium">None</span>
                            <span class="text-muted-foreground ml-auto text-xs">Keep every column fixed width</span>
                        </Label>
                        {#each visibleColumns as column, index (column.id)}
                            <div
                                class={[
                                    'bg-background flex min-h-11 cursor-grab items-stretch rounded-lg border text-sm shadow-xs transition-colors active:cursor-grabbing',
                                    supportsColumnDateFormat(column.columnDef.meta) && 'max-sm:flex-wrap',
                                    draggedColumnId === column.id && 'bg-muted ring-ring/40 ring-2'
                                ]}
                                draggable="true"
                                ondragstart={(event) => handleDragStart(event, column.id)}
                                ondragover={(event) => handleDragOver(event, column.id)}
                                ondragend={handleDragEnd}
                                role="listitem"
                            >
                                <Button
                                    variant="ghost"
                                    size="icon-sm"
                                    class="hover:bg-muted/70 ml-1 shrink-0 self-center"
                                    disabled={!canRemoveColumn(column)}
                                    onclick={() => removeColumn(column)}
                                    aria-label={`Remove ${getColumnLabel(column)} column`}
                                >
                                    <X class="shrink-0" aria-hidden="true" />
                                </Button>
                                <span class="min-w-0 flex-1 self-center truncate px-2 text-left font-medium">{getColumnLabel(column)}</span>
                                {#if supportsColumnWrapping(column.columnDef.meta)}
                                    <Label
                                        class="hover:bg-muted/70 flex w-16 shrink-0 cursor-pointer items-center justify-center gap-2 rounded-md text-xs font-normal"
                                        for={`wrap-column-${column.id}`}
                                    >
                                        <Checkbox
                                            aria-label={`${getColumnLabel(column)} wrap text`}
                                            checked={wrappedColumnIds.includes(column.id)}
                                            id={`wrap-column-${column.id}`}
                                            onCheckedChange={(checked) => setColumnWrapped(column.id, checked)}
                                        />
                                        Wrap
                                    </Label>
                                {:else if supportsColumnDateFormat(column.columnDef.meta)}
                                    <Select.Root
                                        type="single"
                                        value={parseDateFormat(columnFormats[column.id])}
                                        onValueChange={(value) => setColumnDateFormat(column.id, value)}
                                    >
                                        <Select.Trigger
                                            aria-label={`${getColumnLabel(column)} format`}
                                            class="w-28 self-center text-xs max-sm:order-last max-sm:mx-2 max-sm:mb-2 max-sm:w-[calc(100%-1rem)]"
                                            size="sm"
                                        >
                                            {dateFormatOptions[parseDateFormat(columnFormats[column.id])].label}
                                        </Select.Trigger>
                                        <Select.Content align="end">
                                            {#each DATE_FORMATS as option (option)}
                                                <Select.Item value={option} label={dateFormatOptions[option].label}>
                                                    <div>
                                                        {dateFormatOptions[option].label}
                                                        <Muted class="text-xs">{dateFormatOptions[option].example}</Muted>
                                                    </div>
                                                </Select.Item>
                                            {/each}
                                        </Select.Content>
                                    </Select.Root>
                                {:else}
                                    <span class="w-16 shrink-0" aria-hidden="true"></span>
                                {/if}
                                <Label
                                    class="hover:bg-muted/70 mr-1 flex shrink-0 cursor-pointer items-center gap-2 rounded-md px-2 text-xs font-normal"
                                    for={`auto-fill-column-${column.id}`}
                                >
                                    <RadioGroup.Item
                                        aria-label={`${getColumnLabel(column)} auto fill`}
                                        id={`auto-fill-column-${column.id}`}
                                        value={column.id}
                                    />
                                    Auto fill
                                </Label>
                                <div class="flex shrink-0 items-center gap-1">
                                    <Button variant="ghost" size="icon-sm" onclick={() => moveColumnUp(column.id)} disabled={index === 0} title="Move up">
                                        <ChevronUp />
                                        <span class="sr-only">Move {getColumnLabel(column)} up</span>
                                    </Button>
                                    <Button
                                        variant="ghost"
                                        size="icon-sm"
                                        onclick={() => moveColumnDown(column.id)}
                                        disabled={index === visibleColumns.length - 1}
                                        title="Move down"
                                    >
                                        <ChevronDown />
                                        <span class="sr-only">Move {getColumnLabel(column)} down</span>
                                    </Button>
                                    <GripVertical class="text-muted-foreground/70" aria-hidden="true" />
                                </div>
                            </div>
                        {/each}
                    </RadioGroup.Root>
                </div>
            </section>
        </div>

        <Dialog.Footer class="mx-0 mb-0 rounded-b-xl px-6 py-4">
            <Button variant="outline" onclick={resetColumns}>
                <RotateCcw data-icon="inline-start" />
                Reset to default
            </Button>
            <Dialog.Close>
                {#snippet child({ props })}
                    <Button {...props}>Done</Button>
                {/snippet}
            </Dialog.Close>
        </Dialog.Footer>
    </Dialog.Content>
</Dialog.Root>
