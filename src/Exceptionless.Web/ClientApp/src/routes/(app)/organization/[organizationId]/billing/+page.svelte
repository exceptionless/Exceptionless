<script lang="ts">
    import { PUBLIC_STRIPE_PUBLISHABLE_KEY } from '$app/env/public';
    import { resolve } from '$app/paths';
    import { page } from '$app/state';
    import { createTable } from '@tanstack/svelte-table';

    import type { InvoiceGridModel } from '#features/organizations/models.ts';
    import type { TableCursorPagingParameters } from '#features/shared/table.svelte.ts';

    import ErrorMessage from '#comp/error-message.svelte';
    import { A } from '#comp/typography/index.ts';
    import { Skeleton } from '#comp/ui/skeleton/index.ts';
    import InvoicesDataTable from '#features/billing/components/table/invoices-data-table.svelte';
    import { getTableOptions } from '#features/billing/components/table/invoices-options.svelte.ts';
    import { ChangePlanDialog } from '#features/billing/index.ts';
    import { getInvoicesQuery, getOrganizationQuery } from '#features/organizations/api.svelte.ts';
    import OrganizationBillingInformationForm from '#features/organizations/components/organization-billing-information-form.svelte';
    import { createQueryParameters } from '#shared/query-params/index.ts';

    const organizationQuery = getOrganizationQuery({
        route: {
            get id() {
                return page.params.organizationId;
            }
        }
    });

    const canChangePlan = $derived(!!organizationQuery.data && !!PUBLIC_STRIPE_PUBLISHABLE_KEY);

    const params = createQueryParameters({
        defaults: {
            changePlan: false
        },
        history: 'push',
        schema: {
            after: 'string',
            before: 'string',
            changePlan: 'boolean',
            page: 'number'
        }
    });

    const invoicesQueryParameters: TableCursorPagingParameters = $state({
        get after() {
            return params.after ?? undefined;
        },
        set after(value) {
            params.after = value ?? null;
        },
        get before() {
            return params.before ?? undefined;
        },
        set before(value) {
            params.before = value ?? null;
        },
        get page() {
            return params.page ?? undefined;
        },
        set page(value) {
            params.page = value ?? null;
        }
    });

    const invoicesQuery = getInvoicesQuery({
        get params() {
            return {
                after: invoicesQueryParameters.after,
                before: invoicesQueryParameters.before
            };
        },
        route: {
            get organizationId() {
                return page.params.organizationId!;
            }
        }
    });

    const table = createTable(getTableOptions(invoicesQueryParameters, invoicesQuery, handleOpenInvoice));

    let changePlanDialogOpen = $state(!!params.changePlan);

    function handleChangePlan() {
        changePlanDialogOpen = true;
        params.changePlan = true;
    }

    function handleChangePlanClose() {
        changePlanDialogOpen = false;
        params.changePlan = false;
    }

    function handleOpenInvoice(invoice: InvoiceGridModel) {
        window.open(
            resolve('/(app)/payment/[id]', {
                id: invoice.id
            }),
            '_blank'
        );
    }
</script>

<div class="space-y-6">
    {#if organizationQuery.isLoading}
        <div class="space-y-4">
            <Skeleton class="h-12 w-3/4" />
            <Skeleton class="h-50 w-full" />
        </div>
    {:else if organizationQuery.isLoadingError}
        <ErrorMessage message="Unable to load organization data." />
    {:else}
        <div class="space-y-6">
            <p>
                You are currently on the
                {#if canChangePlan}
                    <A onclick={handleChangePlan}>
                        <strong>{organizationQuery.data?.plan_name}</strong> plan
                    </A>
                {:else}
                    <strong>{organizationQuery.data?.plan_name}</strong> plan
                {/if}.
                {#if canChangePlan}
                    <A onclick={handleChangePlan}>Change your plan or billing information.</A>
                {/if}
            </p>

            {#if organizationQuery.data}
                {#key organizationQuery.data.id}
                    <OrganizationBillingInformationForm organization={organizationQuery.data} />
                {/key}
            {/if}

            {#if invoicesQuery.error}
                <ErrorMessage message="Unable to load invoice data." />
            {:else}
                <InvoicesDataTable isLoading={invoicesQuery.isLoading} rowClick={handleOpenInvoice} {table} />
            {/if}
        </div>
    {/if}
</div>

{#if changePlanDialogOpen && organizationQuery.data}
    <ChangePlanDialog onclose={handleChangePlanClose} organization={organizationQuery.data} />
{/if}
