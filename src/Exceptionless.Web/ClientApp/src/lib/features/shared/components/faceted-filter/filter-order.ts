import { getContext, setContext } from 'svelte';

import type { IFilter } from './models';

export type FilterDropPosition = 'after' | 'before';

/** Lets a chip's popover move that chip, so reordering works from the keyboard as well as by dragging. */
export interface FilterOrderContext {
    readonly canMoveLeft: boolean;
    readonly canMoveRight: boolean;
    moveLeft(): void;
    moveRight(): void;
}

const filterOrderKey = Symbol('faceted-filter-order');

export function getFilterOrderContext(): FilterOrderContext | undefined {
    return getContext<FilterOrderContext | undefined>(filterOrderKey);
}

/** Moves a filter before or after another one, keeping every other filter (including hidden ones) where it was. */
export function moveFilter(filters: IFilter[], filterId: string, targetId: string, position: FilterDropPosition): IFilter[] {
    const moving = filters.find((filter) => filter.id === filterId);
    if (!moving || filterId === targetId) {
        return filters;
    }

    const remaining = filters.filter((filter) => filter.id !== filterId);
    const targetIndex = remaining.findIndex((filter) => filter.id === targetId);
    if (targetIndex === -1) {
        return filters;
    }

    remaining.splice(position === 'before' ? targetIndex : targetIndex + 1, 0, moving);
    return remaining.every((filter, index) => filter === filters[index]) ? filters : remaining;
}

export function setFilterOrderContext(context: FilterOrderContext): void {
    setContext(filterOrderKey, context);
}
