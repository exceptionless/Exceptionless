<script lang="ts">
    import { createForm } from '@tanstack/svelte-form';
    import { watch } from 'runed';
    import { toast } from 'svelte-sonner';

    import type { ViewOrganization } from '#features/organizations/models.ts';

    import ErrorMessage from '#comp/error-message.svelte';
    import { Muted } from '#comp/typography/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Field from '#comp/ui/field/index.ts';
    import { Input } from '#comp/ui/input/index.ts';
    import { Textarea } from '#comp/ui/textarea/index.ts';
    import { updateOrganizationData } from '#features/organizations/api.svelte.ts';
    import { type OrganizationBillingInformationFormData, OrganizationBillingInformationSchema } from '#features/organizations/schemas.ts';
    import { ariaInvalid, getFormErrorMessages, getProblemMessage, mapFieldErrors } from '#features/shared/validation.ts';

    interface Props {
        organization: ViewOrganization;
    }

    let { organization }: Props = $props();

    // Each field name is also the organization data key that stores it.
    const fields = [
        {
            label: 'Billing name',
            name: 'billing_name',
            placeholder: 'Acme, Inc.'
        },
        {
            label: 'Billing address',
            name: 'billing_address',
            placeholder: '123 Main Street\nAnytown, ST 12345\nUnited States'
        },
        {
            label: 'VAT ID',
            name: 'billing_vat_id',
            placeholder: 'DE123456789'
        },
        {
            label: 'VAT number',
            name: 'billing_vat_number',
            placeholder: '123456789'
        }
    ] as const;

    const savedValues = $derived.by((): OrganizationBillingInformationFormData => {
        // The API ignores the case of a key and returns the casing it was first stored with.
        const data: Partial<OrganizationBillingInformationFormData> = Object.fromEntries(
            Object.entries(organization.data ?? {}).map(([key, value]) => [key.toLowerCase(), value])
        );
        return {
            billing_address: data.billing_address ?? '',
            billing_name: data.billing_name ?? '',
            billing_vat_id: data.billing_vat_id ?? '',
            billing_vat_number: data.billing_vat_number ?? ''
        };
    });

    const updateData = updateOrganizationData({
        route: {
            get id() {
                return organization.id;
            }
        }
    });

    const form = createForm(() => ({
        defaultValues: savedValues,
        validators: {
            onSubmitAsync: async ({ value }) => {
                // Send only the fields edited here so this form never overwrites a value someone else just saved.
                const changes = Object.fromEntries(fields.filter(({ name }) => form.getFieldMeta(name)?.isDirty).map(({ name }) => [name, value[name].trim()]));

                try {
                    await updateData.mutateAsync(changes);
                    form.reset({
                        ...savedValues,
                        ...changes
                    });
                    toast.success('Billing information saved.');
                    return null;
                } catch (error: unknown) {
                    return {
                        form: getProblemMessage(error, 'Unable to save billing information. Please try again.')
                    };
                }
            }
        }
    }));

    // Once one field is edited, the form no longer picks up new defaults. Show what someone else saved in the other fields.
    watch(
        () => savedValues,
        () => {
            for (const { name } of fields) {
                if (!form.getFieldMeta(name)?.isDirty) {
                    form.resetField(name);
                }
            }
        }
    );
</script>

<form
    class="space-y-4"
    onsubmit={(e) => {
        e.preventDefault();
        e.stopPropagation();
        form.handleSubmit();
    }}
>
    <Muted>These details are stored with your organization. They are not added to invoices.</Muted>
    <form.Subscribe selector={(state) => state.errors}>
        {#snippet children(errors)}
            <ErrorMessage message={getFormErrorMessages(errors)} />
        {/snippet}
    </form.Subscribe>
    <Field.Group class="grid gap-5 md:grid-cols-2">
        {#each fields as { label, name, placeholder } (name)}
            <!-- The API has no length limits, so a stored value can be too long. Check a field only when it was edited here. -->
            <form.Field
                {name}
                validators={{
                    onSubmit: ({ fieldApi }) =>
                        fieldApi.state.meta.isDirty ? fieldApi.parseValueWithSchema(OrganizationBillingInformationSchema.shape[name]) : undefined
                }}
            >
                {#snippet children(field)}
                    {@const Control = name === 'billing_address' ? Textarea : Input}
                    <Field.Field data-invalid={ariaInvalid(field)}>
                        <Field.Label for={name}>{label}</Field.Label>
                        <Control
                            id={name}
                            {name}
                            {placeholder}
                            value={field.state.value}
                            oninput={(e: Event & { currentTarget: HTMLInputElement | HTMLTextAreaElement }) => {
                                const { value } = e.currentTarget;
                                if (value === form.options.defaultValues?.[name]) {
                                    form.resetField(name);
                                } else {
                                    field.handleChange(value);
                                }
                            }}
                            disabled={updateData.isPending}
                            aria-invalid={ariaInvalid(field)}
                        />
                        <Field.Error errors={mapFieldErrors(field.state.meta.errors)} />
                    </Field.Field>
                {/snippet}
            </form.Field>
        {/each}
    </Field.Group>
    <form.Subscribe selector={(state) => [state.isDirty, state.isSubmitting]}>
        {#snippet children([isDirty, isSubmitting])}
            <Button type="submit" disabled={!isDirty || isSubmitting}>{isSubmitting ? 'Saving...' : 'Save billing information'}</Button>
        {/snippet}
    </form.Subscribe>
</form>
