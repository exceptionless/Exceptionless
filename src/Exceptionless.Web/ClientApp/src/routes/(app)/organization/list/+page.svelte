<script lang="ts">
    import { goto } from '$app/navigation';
    import { resolve } from '$app/paths';
    import Plus from '@lucide/svelte/icons/plus';
    import { createTable } from '@tanstack/svelte-table';

    import type { ViewOrganization } from '#features/organizations/models.ts';
    import type { TableMemoryPagingParameters } from '#features/shared/table.svelte.ts';

    import DataTablePager from '#comp/data-table/data-table-pager.svelte';
    import DataTableViewOptions from '#comp/data-table/data-table-view-options.svelte';
    import { H3 } from '#comp/typography/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import { Input } from '#comp/ui/input/index.ts';
    import { type GetOrganizationsParams, getOrganizationsQuery } from '#features/organizations/api.svelte.ts';
    import { getTableOptions } from '#features/organizations/components/table/options.svelte.ts';
    import OrganizationsDataTable from '#features/organizations/components/table/organizations-data-table.svelte';
    import { organization } from '#features/organizations/context.svelte.ts';
    import { useHideOrganizationNotifications } from '#features/organizations/hooks/use-hide-organization-notifications.svelte.ts';
    import { ORGANIZATION_USAGE_REFETCH_INTERVAL_MS } from '#features/organizations/utils.ts';
    import { createQueryParameters } from '#shared/query-params/index.ts';

    const DEFAULT_PARAMS = {
        filter: ''
    };

    const queryParams = createQueryParameters({
        defaults: DEFAULT_PARAMS,
        history: 'push',
        schema: {
            filter: 'string'
        }
    });

    const organizationsQueryParameters: GetOrganizationsParams & TableMemoryPagingParameters = $state({
        get filter() {
            return queryParams.filter!;
        },
        set filter(value) {
            queryParams.filter = value;
        },
        mode: 'stats'
    });

    const organizationsQuery = getOrganizationsQuery({
        // The API returns every organization, so the table's page and limit are not part of the request.
        get params() {
            return {
                filter: organizationsQueryParameters.filter,
                mode: organizationsQueryParameters.mode
            };
        },
        refetchInterval: ORGANIZATION_USAGE_REFETCH_INTERVAL_MS
    });

    const table = createTable(getTableOptions<ViewOrganization>(organizationsQueryParameters, organizationsQuery));

    async function addOrganization() {
        await goto(resolve('/(app)/organization/add'));
    }

    async function rowClick(org: ViewOrganization) {
        if (org.id) {
            organization.current = org.id;
            await goto(
                resolve('/(app)/organization/[organizationId]/manage', {
                    organizationId: org.id
                })
            );
        }
    }

    function rowHref(org: ViewOrganization): string {
        return resolve('/(app)/organization/[organizationId]/manage', {
            organizationId: org.id
        });
    }

    useHideOrganizationNotifications();
</script>

<div class="flex flex-col gap-4">
    <div class="flex flex-wrap items-start justify-between gap-4">
        <div class="flex flex-col gap-1">
            <H3>Organizations</H3>
        </div>
    </div>
    <OrganizationsDataTable isLoading={organizationsQuery.isLoading} {rowClick} {rowHref} {table}>
        {#snippet toolbarChildren()}
            <Input type="search" placeholder="Filter organizations..." class="flex-1" bind:value={organizationsQueryParameters.filter} />
            <DataTableViewOptions size="icon-lg" {table} />
            <Button size="icon-lg" onclick={addOrganization} title="Add Organization">
                <Plus class="size-4" aria-hidden="true" />
                <span class="sr-only">Add Organization</span>
            </Button>
        {/snippet}
        {#snippet footerChildren()}
            <DataTablePager value={table.store.state.pagination.pageSize} {table} />
        {/snippet}
    </OrganizationsDataTable>
</div>
