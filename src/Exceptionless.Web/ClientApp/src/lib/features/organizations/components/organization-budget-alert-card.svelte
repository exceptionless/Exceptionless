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
            // An older API instance omits the field during a rolling deploy.
            thresholds: organization.budget_alert_thresholds?.join(', ') ?? ''
        } as BudgetAlertFormData,
        validators: {
            onSubmit: BudgetAlertSchema,
            onSubmitAsync: async ({ value }) => {
                toast.dismiss(toastId);
                const thresholds = parseBudgetAlertThresholds(value.thresholds);
                try {
                    const saved = await update.mutateAsync({
                        budget_alert_thresholds: thresholds
                    });
                    // An older API instance ignores the field but still reports success. Keep the edits so they can be saved again.
                    if (saved.budget_alert_thresholds?.join() !== thresholds.join()) {
                        toastId = toast.error('Budget alerts were not saved. Please try again.');
                        return {
                            form: 'The server did not save these thresholds. It may still be updating, so try again in a few minutes.'
                        };
                    }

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
        <Card.Description>
            Email verified members when monthly usage reaches these percentages of the event allowance. If several are reached together, only the highest is
            sent.
        </Card.Description>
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
                            Up to 5 comma-separated whole numbers from 1 to 99. Leave empty to turn alerts off.
                        </Field.Description>
                        <Field.Error errors={mapFieldErrors(field.state.meta.errors)} />
                    </Field.Field>
                {/snippet}
            </form.Field>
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
