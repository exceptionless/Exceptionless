import type { Component } from 'svelte';

import { SvelteMap } from 'svelte/reactivity';

import type { FacetedFilterProps, IFilter } from './models';

export interface FacetFilterBuilder<TFilter extends IFilter> {
    component: Component<FacetedFilterProps<TFilter>>;
    create: (filter?: TFilter) => TFilter;
    /** Pinned chips render first, lowest value first, so scope filters stay put; the rest keep the order they were added. */
    pinned?: number;
    priority: number;
    title: string;
}

export const builderContext = new SvelteMap<string, FacetFilterBuilder<IFilter>>();
