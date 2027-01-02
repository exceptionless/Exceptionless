<script lang="ts">
    import Layers from '@lucide/svelte/icons/layers';

    import { Badge } from '#comp/ui/badge/index.ts';
    import { Button } from '#comp/ui/button/index.ts';

    import { getDuplicateStacksQuery } from '../api.svelte';
    import DuplicateStacksDialog from './dialogs/duplicate-stacks-dialog.svelte';

    interface Props {
        organizationId: string | undefined;
        /** Only suggest stacks of these projects. Empty for all. */
        projectIds?: string[];
    }

    let { organizationId, projectIds = [] }: Props = $props();
    let open = $state(false);

    const duplicatesQuery = getDuplicateStacksQuery({
        params: {
            get project_id() {
                return projectIds.length === 1 ? projectIds[0] : undefined;
            }
        },
        route: {
            get organizationId() {
                return organizationId;
            }
        }
    });

    function openDialog(): void {
        open = true;
        if (duplicatesQuery.isStale) {
            void duplicatesQuery.refetch();
        }
    }

    const groups = $derived((duplicatesQuery.data ?? []).filter((group) => projectIds.length === 0 || projectIds.includes(group.project_id)));
    // The server returns at most 50 groups, plus what Exie found.
    const count = $derived(duplicatesQuery.isPending ? '…' : groups.length >= 50 ? '50+' : groups.length);
</script>

<!-- Always there, with room for the count, so the page doesn't move when the duplicates load. -->
<Button class="h-9 max-sm:px-2" onclick={openDialog} title="Review stacks that look like the same problem" variant="outline">
    <Layers aria-hidden="true" data-icon="inline-start" />
    <span class="max-sm:sr-only">Duplicates</span>
    <Badge class="min-w-8 tabular-nums" variant="secondary">{count}</Badge>
</Button>

{#if open}
    <DuplicateStacksDialog bind:open {groups} isLoading={duplicatesQuery.isPending} showProject={projectIds.length !== 1} />
{/if}
