<script lang="ts">
	import { Button } from "#comp/ui/button/index.ts";
	import PanelLeftIcon from '@lucide/svelte/icons/panel-left';
	import { cn } from "#lib/utils.ts";
	import type { ComponentProps } from "svelte";
	import { useSidebar } from "./context.svelte.ts";

	let {
		ref = $bindable(null),
		class: className,
		onclick,
		...restProps
	}: ComponentProps<typeof Button> & {
		onclick?: (e: MouseEvent) => void;
	} = $props();

	const sidebar = useSidebar();
</script>

<Button
	bind:ref
	data-sidebar="trigger"
	data-slot="sidebar-trigger"
	variant="ghost"
	size="icon-sm"
	class={cn(className)}
	type="button"
	onclick={(e) => {
		onclick?.(e);
		sidebar.toggle();
	}}
	{...restProps}
>
	<PanelLeftIcon class="cn-rtl-flip" />
	<span class="sr-only">Toggle Sidebar</span>
</Button>
