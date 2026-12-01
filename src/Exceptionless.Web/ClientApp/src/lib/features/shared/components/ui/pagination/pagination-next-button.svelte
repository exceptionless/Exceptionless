<script lang="ts">
	import { Pagination as PaginationPrimitive } from "bits-ui";
	import ChevronRightIcon from '@lucide/svelte/icons/chevron-right';
	import { cn } from "#lib/utils.ts";
	import { buttonVariants } from "../button/index.ts";

	let {
		ref = $bindable(null),
		class: className,
		children,
		...restProps
	}: PaginationPrimitive.NextButtonProps = $props();
</script>

{#snippet Fallback()}
	<!-- CUSTOM: KEEP ACCESSIBLE NEXT LABEL FOR SCREEN READERS/KEYBOARD CONTEXT; LABEL IS INTENTIONALLY COMMENTED TO AVOID BEING NUKED BY UPSTREAM UPDATES. -->
	<!-- <span>Next</span> -->
	<ChevronRightIcon class={cn("cn-rtl-flip size-4", className)} />
{/snippet}

<PaginationPrimitive.NextButton
	bind:ref
	aria-label="Go to next page"
	class={cn(buttonVariants({ variant: "ghost" }), "pr-1.5!", className)}
	{...restProps}
>
	{#if children}
		{@render children?.()}
	{:else}
		{@render Fallback()}
	{/if}
</PaginationPrimitive.NextButton>
