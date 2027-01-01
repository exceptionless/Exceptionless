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
</script>

{#if groups.length > 0}
    <Button class="h-9" onclick={openDialog} title="Review stacks that look like the same problem" variant="outline">
        <Layers aria-hidden="true" data-icon="inline-start" />
        Duplicates
        <Badge variant="secondary">{groups.length}</Badge>
    </Button>
{/if}

{#if open}
    <DuplicateStacksDialog bind:open {groups} showProject={projectIds.length !== 1} />
{/if}
