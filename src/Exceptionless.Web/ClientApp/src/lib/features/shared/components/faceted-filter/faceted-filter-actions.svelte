<script lang="ts">
    import ChevronLeft from '@lucide/svelte/icons/chevron-left';
    import ChevronRight from '@lucide/svelte/icons/chevron-right';
    import Eraser from '@lucide/svelte/icons/eraser';
    import Eye from '@lucide/svelte/icons/eye';
    import EyeOff from '@lucide/svelte/icons/eye-off';
    import HelpCircle from '@lucide/svelte/icons/help-circle';
    import Trash2 from '@lucide/svelte/icons/trash-2';

    import { Button } from '#comp/ui/button/index.ts';
    import * as Tooltip from '#comp/ui/tooltip/index.ts';

    import { getFilterOrderContext } from './filter-order';

    interface Props {
        clear: () => void;
        helpHref?: string;
        helpLabel?: string;
        hidden?: boolean;
        remove: () => void;
        showClear: boolean;
        toggleHidden?: () => void;
    }

    let { clear, helpHref, helpLabel = 'Open filter documentation', hidden = false, remove, showClear, toggleHidden }: Props = $props();

    // aria-disabled instead of disabled keeps keyboard focus on the button when the chip reaches either end.
    const order = getFilterOrderContext();
</script>

<div class="flex items-center justify-between gap-2 border-t px-2 py-1">
    {#if helpHref}
        <Tooltip.Root>
            <Tooltip.Trigger>
                {#snippet child({ props })}
                    <Button {...props} href={helpHref} target="_blank" rel="noopener noreferrer" variant="ghost" size="icon-sm" aria-label={helpLabel}>
                        <HelpCircle class="text-muted-foreground size-4" />
                    </Button>
                {/snippet}
            </Tooltip.Trigger>
            <Tooltip.Content>{helpLabel}</Tooltip.Content>
        </Tooltip.Root>
    {/if}
    {#if order && (order.canMoveLeft || order.canMoveRight)}
        <div class="flex items-center gap-0.5">
            <Tooltip.Root>
                <Tooltip.Trigger>
                    {#snippet child({ props })}
                        <Button
                            {...props}
                            variant="ghost"
                            size="icon-sm"
                            class="aria-disabled:opacity-50"
                            onclick={() => order.canMoveLeft && order.moveLeft()}
                            aria-disabled={!order.canMoveLeft}
                            aria-label="Move filter left"
                        >
                            <ChevronLeft class="text-muted-foreground size-4" />
                        </Button>
                    {/snippet}
                </Tooltip.Trigger>
                <Tooltip.Content>Move left</Tooltip.Content>
            </Tooltip.Root>
            <Tooltip.Root>
                <Tooltip.Trigger>
                    {#snippet child({ props })}
                        <Button
                            {...props}
                            variant="ghost"
                            size="icon-sm"
                            class="aria-disabled:opacity-50"
                            onclick={() => order.canMoveRight && order.moveRight()}
                            aria-disabled={!order.canMoveRight}
                            aria-label="Move filter right"
                        >
                            <ChevronRight class="text-muted-foreground size-4" />
                        </Button>
                    {/snippet}
                </Tooltip.Trigger>
                <Tooltip.Content>Move right</Tooltip.Content>
            </Tooltip.Root>
        </div>
    {/if}
    <div class="ml-auto flex items-center gap-0.5">
        {#if showClear}
            <Tooltip.Root>
                <Tooltip.Trigger>
                    {#snippet child({ props })}
                        <Button {...props} variant="ghost" size="icon-sm" onclick={clear} aria-label="Clear filter value">
                            <Eraser class="text-muted-foreground size-4" />
                        </Button>
                    {/snippet}
                </Tooltip.Trigger>
                <Tooltip.Content>Clear value</Tooltip.Content>
            </Tooltip.Root>
        {/if}
        {#if toggleHidden}
            <Tooltip.Root>
                <Tooltip.Trigger>
                    {#snippet child({ props })}
                        <Button {...props} variant="ghost" size="icon-sm" onclick={toggleHidden} aria-label={hidden ? 'Show filter' : 'Hide filter'}>
                            {#if hidden}
                                <Eye class="text-muted-foreground size-4" />
                            {:else}
                                <EyeOff class="text-muted-foreground size-4" />
                            {/if}
                        </Button>
                    {/snippet}
                </Tooltip.Trigger>
                <Tooltip.Content>{hidden ? 'Show filter' : 'Hide filter'}</Tooltip.Content>
            </Tooltip.Root>
        {/if}
        <Tooltip.Root>
            <Tooltip.Trigger>
                {#snippet child({ props })}
                    <Button {...props} variant="ghost" size="icon-sm" onclick={remove} aria-label="Remove filter">
                        <Trash2 class="text-muted-foreground size-4" />
                    </Button>
                {/snippet}
            </Tooltip.Trigger>
            <Tooltip.Content>Remove filter</Tooltip.Content>
        </Tooltip.Root>
    </div>
</div>
