<script lang="ts">
    import type { Snippet } from 'svelte';

    import { cn } from '#lib/utils.ts';

    import { type FilterDropPosition, setFilterOrderContext } from './filter-order';

    interface Props {
        canMoveLeft: boolean;
        canMoveRight: boolean;
        children: Snippet;
        dimmed?: boolean;
        dragging?: boolean;
        dropPosition?: FilterDropPosition;
        moveLeft: () => void;
        moveRight: () => void;
        ondragend?: (event: DragEvent) => void;
        ondragover?: (event: DragEvent) => void;
        ondragstart?: (event: DragEvent) => void;
        ondrop?: (event: DragEvent) => void;
        reorderable: boolean;
    }

    let {
        canMoveLeft,
        canMoveRight,
        children,
        dimmed = false,
        dragging = false,
        dropPosition,
        moveLeft,
        moveRight,
        ondragend,
        ondragover,
        ondragstart,
        ondrop,
        reorderable
    }: Props = $props();

    setFilterOrderContext({
        get canMoveLeft() {
            return reorderable && canMoveLeft;
        },
        get canMoveRight() {
            return reorderable && canMoveRight;
        },
        moveLeft: () => moveLeft(),
        moveRight: () => moveRight()
    });
</script>

<div
    class={cn('relative', dimmed && 'opacity-70', dragging && 'opacity-40')}
    data-filter-chip
    draggable={reorderable}
    {ondragend}
    {ondragover}
    {ondragstart}
    {ondrop}
    role="group"
>
    {#if dropPosition}
        <span
            class={cn('bg-primary pointer-events-none absolute inset-y-0 w-0.5 rounded-full', dropPosition === 'before' ? '-left-1' : '-right-1')}
            aria-hidden="true"
        ></span>
    {/if}
    {@render children()}
</div>
