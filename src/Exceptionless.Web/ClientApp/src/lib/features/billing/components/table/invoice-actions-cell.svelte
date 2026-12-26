<script lang="ts">
    import CreditCard from '@lucide/svelte/icons/credit-card';
    import File from '@lucide/svelte/icons/file';
    import MoreHorizontal from '@lucide/svelte/icons/more-horizontal';

    import type { InvoiceGridModel } from '#features/organizations/models.ts';

    import { Button } from '#comp/ui/button/index.ts';
    import * as DropdownMenu from '#comp/ui/dropdown-menu/index.ts';
    import GlobalUser from '#features/users/components/global-user.svelte';

    interface Props {
        invoice: InvoiceGridModel;
        onOpen: (invoice: InvoiceGridModel) => void;
    }

    let { invoice, onOpen }: Props = $props();

    function handleViewStripeInvoice() {
        window.open(`https://manage.stripe.com/invoices/in_${encodeURIComponent(invoice.id)}`, '_blank');
    }
</script>

<DropdownMenu.Root>
    <DropdownMenu.Trigger>
        {#snippet child({ props })}
            <Button {...props} variant="outline" size="sm">
                <MoreHorizontal class="size-4" />
                <span class="sr-only">Actions</span>
            </Button>
        {/snippet}
    </DropdownMenu.Trigger>
    <DropdownMenu.Content align="end">
        <DropdownMenu.Item onclick={() => onOpen(invoice)}>
            <File class="mr-2 size-4" />
            View Payment
        </DropdownMenu.Item>
        <GlobalUser>
            <DropdownMenu.Item onclick={handleViewStripeInvoice}>
                <CreditCard class="mr-2 size-4" />
                View Stripe Invoice
            </DropdownMenu.Item>
        </GlobalUser>
    </DropdownMenu.Content>
</DropdownMenu.Root>
