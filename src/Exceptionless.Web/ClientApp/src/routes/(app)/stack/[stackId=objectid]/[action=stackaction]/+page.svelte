<script lang="ts">
    import type { IFilter } from '#comp/faceted-filter/index.ts';

    import { organization } from '#features/organizations/context.svelte.ts';
    import { getStackQuery } from '#features/stacks/api.svelte.ts';
    import StackActionPage from '#features/stacks/components/stack-action-page.svelte';

    import type { PageProps } from './$types';

    import { getDetailsNavigationOptions, redirectToEventsWithFilter } from '../../../redirect-to-events.svelte.ts';

    let { params }: PageProps = $props();
    const stackQuery = getStackQuery({
        route: {
            get id() {
                return params.stackId;
            }
        }
    });

    async function filterChanged(filter: IFilter) {
        await redirectToEventsWithFilter(organization.current, filter, getDetailsNavigationOptions(stackQuery.data?.first_occurrence));
    }
</script>

<svelte:head>
    <title>Manage Stack - Exceptionless</title>
</svelte:head>

{#key `${params.stackId}/${params.action}`}
    <StackActionPage stackId={params.stackId} action={params.action} {filterChanged} />
{/key}
