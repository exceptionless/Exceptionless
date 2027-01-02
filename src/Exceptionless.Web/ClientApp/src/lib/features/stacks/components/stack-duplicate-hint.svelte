<script lang="ts">
    import Layers from '@lucide/svelte/icons/layers';

    import { Button } from '#comp/ui/button/index.ts';

    import type { SimilarStack } from '../models';

    interface Props {
        duplicates: SimilarStack[] | undefined;
        onclick: () => void;
    }

    let { duplicates = [], onclick }: Props = $props();
    const duplicate = $derived(duplicates[0]);
</script>

{#if duplicate}
    <Button class="h-6 min-w-0 shrink justify-start" {onclick} size="sm" title={duplicate.title} variant="outline">
        <Layers aria-hidden="true" class="text-primary" />
        <span class="shrink-0 font-semibold">{duplicates.length === 1 ? 'Possible duplicate' : `${duplicates.length} possible duplicates`}</span>
        <span class="text-muted-foreground min-w-0 truncate max-sm:hidden">{duplicate.title}</span>
    </Button>
{/if}
