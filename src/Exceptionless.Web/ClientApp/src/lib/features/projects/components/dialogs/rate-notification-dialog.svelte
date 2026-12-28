<script lang="ts">
    import { ProblemDetails } from '@foundatiofx/fetchclient';
    import { createForm } from '@tanstack/svelte-form';

    import type { RateNotification } from '#features/projects/models.ts';

    import ErrorMessage from '#comp/error-message.svelte';
    import Duration from '#comp/formatters/duration.svelte';
    import * as AlertDialog from '#comp/ui/alert-dialog/index.ts';
    import * as Field from '#comp/ui/field/index.ts';
    import { Input } from '#comp/ui/input/index.ts';
    import * as Select from '#comp/ui/select/index.ts';
    import {
        cooldownMinutesOptions,
        defaultRateNotification,
        rateNotificationEventsOptions,
        windowMinutesOptions
    } from '#features/projects/rate-notifications.ts';
    import { type RateNotificationFormData, RateNotificationSchema } from '#features/projects/schemas.ts';
    import { ariaInvalid, getFormErrorMessages, mapFieldErrors, problemDetailsToFormErrors } from '#features/shared/validation.ts';

    interface Props {
        open: boolean;
        /** The rule to edit. Leave it out to add one. */
        rule?: RateNotification;
        save: (rule: RateNotification) => Promise<void>;
    }

    let { open = $bindable(), rule, save }: Props = $props();

    const durationFields = [
        {
            label: 'Within',
            name: 'window_minutes',
            options: windowMinutesOptions
        },
        {
            label: 'Wait before the next email',
            name: 'cooldown_minutes',
            options: cooldownMinutesOptions
        }
    ] as const;

    // The dialog is mounted each time it opens, so the form starts from the given rule.
    const form = createForm(() => ({
        defaultValues: {
            ...(rule ?? defaultRateNotification)
        } as RateNotificationFormData,
        validators: {
            onSubmit: RateNotificationSchema,
            onSubmitAsync: async ({ value }) => {
                try {
                    await save(value as RateNotification);
                    open = false;
                    return null;
                } catch (error: unknown) {
                    if (error instanceof ProblemDetails) {
                        return problemDetailsToFormErrors(error);
                    }

                    return {
                        form: 'An unexpected error occurred, please try again.'
                    };
                }
            }
        }
    }));
</script>

<AlertDialog.Root bind:open>
    <AlertDialog.Content class="max-h-[calc(100dvh-2rem)] overflow-y-auto sm:max-w-[425px]">
        <form
            onsubmit={(event) => {
                event.preventDefault();
                event.stopPropagation();
                form.handleSubmit();
            }}
        >
            <AlertDialog.Header>
                <AlertDialog.Title>{rule ? 'Edit' : 'Add'} Rate Notification</AlertDialog.Title>
                <AlertDialog.Description>Get an email when this project receives many events in a short time.</AlertDialog.Description>
            </AlertDialog.Header>

            <form.Subscribe selector={(state) => state.errors}>
                {#snippet children(errors)}
                    <ErrorMessage message={getFormErrorMessages(errors)} />
                {/snippet}
            </form.Subscribe>

            <div class="space-y-4 py-4">
                <form.Field name="events">
                    {#snippet children(field)}
                        <Field.Field>
                            <Field.Label for={field.name}>Count</Field.Label>
                            <Select.Root
                                type="single"
                                value={field.state.value}
                                onValueChange={(value) => field.handleChange(value as RateNotification['events'])}
                            >
                                <Select.Trigger id={field.name} class="w-full">
                                    {rateNotificationEventsOptions.find((option) => option.value === field.state.value)?.label}
                                </Select.Trigger>
                                <Select.Content>
                                    {#each rateNotificationEventsOptions as option (option.value)}
                                        <Select.Item value={option.value}>{option.label}</Select.Item>
                                    {/each}
                                </Select.Content>
                            </Select.Root>
                        </Field.Field>
                    {/snippet}
                </form.Field>

                <form.Field name="threshold">
                    {#snippet children(field)}
                        <Field.Field data-invalid={ariaInvalid(field)}>
                            <Field.Label for={field.name}>Threshold</Field.Label>
                            <Input
                                id={field.name}
                                name={field.name}
                                type="number"
                                min="1"
                                max="1000000"
                                step="1"
                                required
                                value={field.state.value}
                                onblur={field.handleBlur}
                                oninput={(event) => field.handleChange(event.currentTarget.valueAsNumber)}
                                aria-invalid={ariaInvalid(field)}
                            />
                            <Field.Error errors={mapFieldErrors(field.state.meta.errors)} />
                        </Field.Field>
                    {/snippet}
                </form.Field>

                {#each durationFields as { label, name, options } (name)}
                    <form.Field {name}>
                        {#snippet children(field)}
                            <Field.Field data-invalid={ariaInvalid(field)}>
                                <Field.Label for={field.name}>{label}</Field.Label>
                                <Select.Root type="single" value={String(field.state.value)} onValueChange={(value) => field.handleChange(Number(value))}>
                                    <Select.Trigger id={field.name} class="w-full"><Duration value={field.state.value * 60 * 1000} /></Select.Trigger>
                                    <Select.Content>
                                        {#each options as minutes (minutes)}
                                            <Select.Item value={String(minutes)}><Duration value={minutes * 60 * 1000} /></Select.Item>
                                        {/each}
                                    </Select.Content>
                                </Select.Root>
                                <Field.Error errors={mapFieldErrors(field.state.meta.errors)} />
                            </Field.Field>
                        {/snippet}
                    </form.Field>
                {/each}
            </div>

            <AlertDialog.Footer>
                <AlertDialog.Cancel type="button">Cancel</AlertDialog.Cancel>
                <form.Subscribe selector={(state) => state.isSubmitting}>
                    {#snippet children(isSubmitting)}
                        <AlertDialog.Action type="submit" disabled={isSubmitting}>Save</AlertDialog.Action>
                    {/snippet}
                </form.Subscribe>
            </AlertDialog.Footer>
        </form>
    </AlertDialog.Content>
</AlertDialog.Root>
