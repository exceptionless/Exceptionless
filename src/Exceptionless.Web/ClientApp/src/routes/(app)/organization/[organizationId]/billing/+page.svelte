<script lang="ts">
    import { PUBLIC_STRIPE_PUBLISHABLE_KEY } from '$app/env/public';
    import { beforeNavigate } from '$app/navigation';
    import { resolve } from '$app/paths';
    import { page } from '$app/state';
    import CreditCard from '@lucide/svelte/icons/credit-card';
    import { createForm } from '@tanstack/svelte-form';
    import { onDestroy, untrack } from 'svelte';
    import { toast } from 'svelte-sonner';
    import { debounce } from 'throttle-debounce';

    import type { InvoiceGridModel } from '#features/organizations/models.ts';

    import ErrorMessage from '#comp/error-message.svelte';
    import { A, Muted } from '#comp/typography/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import * as DropdownMenu from '#comp/ui/dropdown-menu/index.ts';
    import * as Field from '#comp/ui/field/index.ts';
    import { Input } from '#comp/ui/input/index.ts';
    import { Skeleton } from '#comp/ui/skeleton/index.ts';
    import { Textarea } from '#comp/ui/textarea/index.ts';
    import { ChangePlanDialog } from '#features/billing/index.ts';
    import {
        deleteOrganizationDataMutation,
        getInvoicesQuery,
        getOrganizationQuery,
        postOrganizationDataMutation
    } from '#features/organizations/api.svelte.ts';
    import {
        createSerializedBillingInformationSave,
        getOrganizationBillingInformation,
        getOrganizationBillingInformationChanges,
        normalizeOrganizationBillingInformationValue,
        organizationBillingInformationDataKeys,
        saveOrganizationBillingInformationChanges
    } from '#features/organizations/billing-information.ts';
    import BillingInvoices from '#features/organizations/components/billing-invoices.svelte';
    import { type OrganizationBillingInformationFormData, OrganizationBillingInformationSchema } from '#features/organizations/schemas.ts';
    import { ariaInvalid, getFormErrorMessages, getProblemMessage, mapFieldErrors } from '#features/shared/validation.ts';
    import GlobalUser from '#features/users/components/global-user.svelte';
    import { createQueryParameters } from '#shared/query-params/index.ts';

    const organizationId = $derived(page.params.organizationId || '');
    const organizationQuery = getOrganizationQuery({
        route: {
            get id() {
                return organizationId;
            }
        }
    });

    const invoicesQuery = getInvoicesQuery({
        route: {
            get organizationId() {
                return organizationId;
            }
        }
    });

    const updateOrganizationData = postOrganizationDataMutation();
    const removeOrganizationData = deleteOrganizationDataMutation();

    const canChangePlan = $derived(organizationQuery.isSuccess && !!PUBLIC_STRIPE_PUBLISHABLE_KEY);
    const billingInformation = $derived(getOrganizationBillingInformation(organizationQuery.data));

    const params = createQueryParameters({
        defaults: {
            changePlan: false
        },
        history: 'push',
        schema: {
            changePlan: 'boolean'
        }
    });

    let changePlanDialogOpen = $state(!!params.changePlan);
    let initializedOrganizationId: string | undefined;
    let previousBillingInformation = getOrganizationBillingInformation();
    let submittingValues: OrganizationBillingInformationFormData | undefined;
    let toastId = $state<number | string>();
    let saveError = $state<string>();

    const form = createForm(() => ({
        defaultValues: getOrganizationBillingInformation(),
        onSubmit: async ({ value }) => {
            const targetOrganizationId = organizationId;
            if (!targetOrganizationId) {
                return;
            }

            const changes = getOrganizationBillingInformationChanges(getOrganizationBillingInformation(organizationQuery.data), value);
            if (changes.length === 0) {
                return;
            }

            saveError = undefined;
            toast.dismiss(toastId);

            submittingValues = value;
            try {
                await saveOrganizationBillingInformationChanges(changes, {
                    remove: (key) =>
                        removeOrganizationData.mutateAsync({
                            key,
                            organizationId: targetOrganizationId
                        }),
                    set: (key, value) =>
                        updateOrganizationData.mutateAsync({
                            key,
                            organizationId: targetOrganizationId,
                            value
                        })
                });

                if (targetOrganizationId === organizationId) {
                    toastId = toast.success('Successfully updated billing information.');
                }
            } catch (error: unknown) {
                if (targetOrganizationId === organizationId) {
                    saveError = `Error saving billing information. ${getProblemMessage(error, 'Please try again.')}`;
                    toastId = toast.error(saveError);
                }
            } finally {
                submittingValues = undefined;
            }
        },
        validators: {
            onSubmit: OrganizationBillingInformationSchema
        }
    }));

    let destroyed = false;
    const submitBillingInformationForm = createSerializedBillingInformationSave(async (targetOrganizationId) => {
        if (!destroyed && targetOrganizationId === organizationId) {
            await form.handleSubmit();
        }
    });

    const debouncedFormSubmit = debounce(1000, (targetOrganizationId: string) => {
        void submitBillingInformationForm(targetOrganizationId);
    });

    function discardBillingInformationChanges() {
        debouncedFormSubmit.cancel({
            upcomingOnly: true
        });
        toast.dismiss(toastId);
        saveError = undefined;
        form.reset(billingInformation);
    }

    function retryBillingInformationSave() {
        debouncedFormSubmit.cancel({
            upcomingOnly: true
        });
        void submitBillingInformationForm(organizationId);
    }

    beforeNavigate(({ cancel, willUnload }) => {
        const hasChanges = getOrganizationBillingInformationChanges(getOrganizationBillingInformation(organizationQuery.data), form.state.values).length > 0;
        if (!hasChanges && !form.state.isSubmitting) {
            return;
        }

        cancel();
        if (!willUnload) {
            toast.dismiss(toastId);
            if ((saveError || form.state.errors.length > 0) && !form.state.isSubmitting) {
                toastId = toast.info('Retry or discard your billing changes before leaving.');
                return;
            }

            toastId = toast.info('Please wait for billing information to finish saving, then try navigating again.');
            retryBillingInformationSave();
        }
    });

    $effect(() => {
        if (!organizationQuery.isSuccess) {
            return;
        }

        const current = billingInformation;
        const currentOrganizationId = organizationId;
        untrack(() => {
            if (initializedOrganizationId !== currentOrganizationId) {
                debouncedFormSubmit.cancel({
                    upcomingOnly: true
                });
                saveError = undefined;
                form.reset(current);
                initializedOrganizationId = currentOrganizationId;
            } else {
                for (const field of Object.keys(organizationBillingInformationDataKeys) as (keyof OrganizationBillingInformationFormData)[]) {
                    const previous = previousBillingInformation[field];
                    if (current[field] === previous) {
                        continue;
                    }

                    // Acknowledging an in-flight write must preserve edits made after submission.
                    const saveAcknowledged =
                        submittingValues &&
                        normalizeOrganizationBillingInformationValue(submittingValues[field]) === normalizeOrganizationBillingInformationValue(current[field]);
                    if (
                        !saveAcknowledged &&
                        normalizeOrganizationBillingInformationValue(form.state.values[field]) === normalizeOrganizationBillingInformationValue(previous)
                    ) {
                        form.setFieldValue(field, current[field], {
                            dontUpdateMeta: true
                        });
                    }
                }
            }

            previousBillingInformation = current;
        });
    });

    onDestroy(() => {
        destroyed = true;
        debouncedFormSubmit.cancel();
    });

    function handleChangePlan() {
        changePlanDialogOpen = true;
        params.changePlan = true;
    }

    function handleChangePlanClose() {
        changePlanDialogOpen = false;
        params.changePlan = false;
    }

    function handleOpenInvoice(invoiceId: string) {
        window.open(
            resolve('/(app)/payment/[id]', {
                id: invoiceId
            }),
            '_blank'
        );
    }

    function handleViewStripeInvoice(invoiceId: string) {
        window.open(`https://manage.stripe.com/invoices/in_${encodeURIComponent(invoiceId)}`, '_blank');
    }
</script>

{#snippet stripeInvoiceAction(invoice: InvoiceGridModel)}
    <GlobalUser>
        <DropdownMenu.Item onclick={() => handleViewStripeInvoice(invoice.id)}>
            <CreditCard class="mr-2 size-4" />
            View Stripe Invoice
        </DropdownMenu.Item>
    </GlobalUser>
{/snippet}

<div class="flex flex-col gap-6">
    <Muted>Billing information and invoices</Muted>

    {#if organizationQuery.isLoading}
        <div class="flex flex-col gap-4">
            <Skeleton class="h-12 w-3/4" />
            <Skeleton class="h-50 w-full" />
        </div>
    {:else if organizationQuery.error}
        <ErrorMessage message="Unable to load organization data." />
    {:else}
        <div class="flex flex-col gap-6">
            <form
                onsubmit={(e) => {
                    e.preventDefault();
                    e.stopPropagation();
                    void submitBillingInformationForm(organizationId);
                }}
            >
                <Muted>These details are stored with this organization. Invoice details come from your billing provider.</Muted>
                <form.Subscribe
                    selector={(state) => ({
                        errors: state.errors,
                        isSubmitting: state.isSubmitting,
                        values: state.values
                    })}
                >
                    {#snippet children({ errors, isSubmitting, values })}
                        <ErrorMessage message={saveError ?? getFormErrorMessages(errors)} />
                        {#if (saveError || errors.length > 0) && getOrganizationBillingInformationChanges(billingInformation, values).length > 0}
                            <div class="mb-4 flex flex-wrap gap-2">
                                <Button type="button" onclick={retryBillingInformationSave} disabled={isSubmitting}>Retry save</Button>
                                <Button type="button" variant="outline" onclick={discardBillingInformationChanges} disabled={isSubmitting}
                                    >Discard changes</Button
                                >
                            </div>
                        {/if}
                    {/snippet}
                </form.Subscribe>

                <Field.Group class="grid gap-5 md:grid-cols-2">
                    <form.Field name="name">
                        {#snippet children(field)}
                            <Field.Field data-invalid={ariaInvalid(field)}>
                                <Field.Label for={field.name}>Billing name</Field.Label>
                                <Input
                                    id={field.name}
                                    name={field.name}
                                    type="text"
                                    placeholder="Acme, Inc."
                                    value={field.state.value}
                                    onblur={field.handleBlur}
                                    oninput={(e) => {
                                        field.handleChange(e.currentTarget.value);
                                        debouncedFormSubmit(organizationId);
                                    }}
                                    aria-invalid={ariaInvalid(field)}
                                />
                                <Field.Error errors={mapFieldErrors(field.state.meta.errors)} />
                            </Field.Field>
                        {/snippet}
                    </form.Field>

                    <form.Field name="vatId">
                        {#snippet children(field)}
                            <Field.Field data-invalid={ariaInvalid(field)}>
                                <Field.Label for={field.name}>VAT ID</Field.Label>
                                <Input
                                    id={field.name}
                                    name={field.name}
                                    type="text"
                                    placeholder="DE123456789"
                                    value={field.state.value}
                                    onblur={field.handleBlur}
                                    oninput={(e) => {
                                        field.handleChange(e.currentTarget.value);
                                        debouncedFormSubmit(organizationId);
                                    }}
                                    aria-invalid={ariaInvalid(field)}
                                />
                                <Field.Error errors={mapFieldErrors(field.state.meta.errors)} />
                            </Field.Field>
                        {/snippet}
                    </form.Field>

                    <form.Field name="address">
                        {#snippet children(field)}
                            <Field.Field data-invalid={ariaInvalid(field)} class="md:col-span-2">
                                <Field.Label for={field.name}>Billing address</Field.Label>
                                <Textarea
                                    id={field.name}
                                    name={field.name}
                                    rows={4}
                                    placeholder="123 Main Street&#10;Anytown, ST 12345&#10;United States"
                                    value={field.state.value}
                                    onblur={field.handleBlur}
                                    oninput={(e) => {
                                        field.handleChange(e.currentTarget.value);
                                        debouncedFormSubmit(organizationId);
                                    }}
                                    aria-invalid={ariaInvalid(field)}
                                />
                                <Field.Error errors={mapFieldErrors(field.state.meta.errors)} />
                            </Field.Field>
                        {/snippet}
                    </form.Field>

                    <form.Field name="vatNumber">
                        {#snippet children(field)}
                            <Field.Field data-invalid={ariaInvalid(field)}>
                                <Field.Label for={field.name}>VAT number</Field.Label>
                                <Input
                                    id={field.name}
                                    name={field.name}
                                    type="text"
                                    placeholder="123456789"
                                    value={field.state.value}
                                    onblur={field.handleBlur}
                                    oninput={(e) => {
                                        field.handleChange(e.currentTarget.value);
                                        debouncedFormSubmit(organizationId);
                                    }}
                                    aria-invalid={ariaInvalid(field)}
                                />
                                <Field.Error errors={mapFieldErrors(field.state.meta.errors)} />
                            </Field.Field>
                        {/snippet}
                    </form.Field>
                </Field.Group>
            </form>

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

            <BillingInvoices
                hasError={!!invoicesQuery.error}
                invoices={invoicesQuery.data?.data ?? undefined}
                isLoading={invoicesQuery.isLoading}
                onopeninvoice={handleOpenInvoice}
                {stripeInvoiceAction}
            />
        </div>
    {/if}
</div>

{#if changePlanDialogOpen && organizationQuery.data}
    <ChangePlanDialog onclose={handleChangePlanClose} organization={organizationQuery.data} />
{/if}
