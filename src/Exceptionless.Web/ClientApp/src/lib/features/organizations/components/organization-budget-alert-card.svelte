<script lang="ts">
    import { createForm } from '@tanstack/svelte-form';
    import { toast } from 'svelte-sonner';

    import type { ViewOrganization } from '#features/organizations/models.ts';

    import ErrorMessage from '#comp/error-message.svelte';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Card from '#comp/ui/card/index.ts';
    import * as Field from '#comp/ui/field/index.ts';
    import { Input } from '#comp/ui/input/index.ts';
    import { Spinner } from '#comp/ui/spinner/index.ts';
    import { Switch } from '#comp/ui/switch/index.ts';
    import { patchOrganization } from '#features/organizations/api.svelte.ts';
    import { type BudgetAlertFormData, BudgetAlertSchema, parseBudgetAlertThresholds } from '#features/organizations/schemas.ts';
    import { ariaInvalid, getFormErrorMessages, getProblemMessage, mapFieldErrors } from '#features/shared/validation.ts';

    interface Props {
        organization: ViewOrganization;
    }

    let { organization }: Props = $props();
    let toastId = $state<number | string>();

    const update = patchOrganization({
        route: {
            get id() {
                return organization.id;
            }
        }
    });

    const form = createForm(() => ({
        defaultValues: {
            enabled: organization.budget_alert_settings?.enabled ?? false,
            thresholds: organization.budget_alert_settings?.thresholds.join(', ') ?? ''
        } as BudgetAlertFormData,
        validators: {
            onSubmit: BudgetAlertSchema,
            onSubmitAsync: async ({ value }) => {
                toast.dismiss(toastId);
                try {
                    await update.mutateAsync({
                        budget_alert_settings: {
                            enabled: value.enabled,
                            thresholds: parseBudgetAlertThresholds(value.thresholds)
                        }
                    });
                    // An edited form ignores new values, so reset it to keep showing changes made elsewhere.
                    form.reset();
                    toastId = toast.success('Successfully updated budget alerts.');
                    return null;
                } catch (error: unknown) {
                    toastId = toast.error('Error saving budget alerts. Please try again.');
                    return {
                        form: getProblemMessage(error, 'An unexpected error occurred.')
                    };
                }
            }
        }
    }));
</script>

<Card.Root>
    <Card.Header>
        <Card.Title>Budget alerts</Card.Title>
        <Card.Description>Email verified members once a month when usage reaches each percentage of the monthly event allowance.</Card.Description>
    </Card.Header>
    <form
        class="flex flex-col gap-(--card-spacing)"
        onsubmit={(event) => {
            event.preventDefault();
            event.stopPropagation();
            form.handleSubmit();
        }}
    >
        <Card.Content>
            <form.Subscribe selector={(state) => state.errors}>
                {#snippet children(errors)}
                    <ErrorMessage message={getFormErrorMessages(errors)} />
                {/snippet}
            </form.Subscribe>

            <Field.Group>
                <form.Field name="enabled">
                    {#snippet children(field)}
                        <Field.Field orientation="horizontal">
                            <Field.Label for={field.name}>Send budget alerts</Field.Label>
                            <Switch id={field.name} checked={field.state.value} onCheckedChange={(checked) => field.handleChange(checked)} />
                        </Field.Field>
                    {/snippet}
                </form.Field>

                <form.Field name="thresholds">
                    {#snippet children(field)}
                        <Field.Field data-invalid={ariaInvalid(field)}>
                            <Field.Label for={field.name}>Threshold percentages</Field.Label>
                            <Input
                                id={field.name}
                                name={field.name}
                                placeholder="For example: 50, 80"
                                value={field.state.value}
                                onblur={field.handleBlur}
                                oninput={(event) => field.handleChange(event.currentTarget.value)}
                                aria-invalid={ariaInvalid(field)}
                                aria-describedby="budget-alert-thresholds-help"
                            />
                            <Field.Description id="budget-alert-thresholds-help">
                                Up to five comma-separated whole numbers from 1 to 99. If several are reached at once, only the highest is emailed.
                            </Field.Description>
                            <Field.Error errors={mapFieldErrors(field.state.meta.errors)} />
                        </Field.Field>
                    {/snippet}
                </form.Field>
            </Field.Group>
        </Card.Content>
        <Card.Footer>
            <form.Subscribe selector={(state) => state.isSubmitting}>
                {#snippet children(isSubmitting)}
                    <Button type="submit" disabled={isSubmitting}>
                        {#if isSubmitting}<Spinner />{/if}
                        Save budget alerts
                    </Button>
                {/snippet}
            </form.Subscribe>
        </Card.Footer>
    </form>
</Card.Root>
