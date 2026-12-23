<script lang="ts">
    import type { ErrorInfo, InnerErrorInfo } from '#features/events/models/event-data.ts';
    import type { DisplayedError } from '#features/events/persistent-event.ts';

    import { Code } from '#comp/typography/index.ts';
    import { getDisplayedErrors, rawStackTraceHasHeader, showsRawStackTrace } from '#features/events/persistent-event.ts';

    import StackTraceFrames from './stack-trace-frames.svelte';
    import StackTraceHeader from './stack-trace-header.svelte';

    interface Props {
        error: ErrorInfo;
    }

    let { error }: Props = $props();

    function chain(root: InnerErrorInfo, printed: string): DisplayedError[] {
        return getDisplayedErrors(root as ErrorInfo, printed).toReversed();
    }
</script>

{#snippet level({ error: item, innerErrors, printed }: DisplayedError)}
    {@const hasHeader = rawStackTraceHasHeader(item)}{#if !hasHeader}<StackTraceHeader error={item} />{/if}{#if showsRawStackTrace(item)}<div
            class={['bg-inherit', !hasHeader && 'pl-[10px]']}
            data-slot="raw-stack-trace"
        >
            {item.raw_stack_trace}
        </div>{:else if item.stack_trace?.length}<StackTraceFrames error={item} />{/if}{#if innerErrors.length}<div
            class="border-border mt-1 ml-[10px] border-l-2 pl-2"
            data-slot="aggregate-errors"
        >
            {#each innerErrors as child, childIndex (childIndex)}<div data-slot="aggregate-child">{@render tree(child, printed)}</div>{/each}
        </div>{/if}
{/snippet}

{#snippet tree(root: InnerErrorInfo, printed: string)}
    {@const errors = chain(root, printed)}{#each errors as item, index (index)}{@render level(item)}{#if index < errors.length - 1}<br />{/if}{/each}
{/snippet}

<pre class="bg-muted/50 border-border max-w-full overflow-x-auto rounded-xl border p-2 whitespace-pre"><Code class="bg-transparent px-0 py-0"
        >{@render tree(error, '')}</Code
    ></pre>
