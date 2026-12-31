<script lang="ts">
    import { createForm } from '@tanstack/svelte-form';
    import { toast } from 'svelte-sonner';

    import type { UpdateProject, ViewProject } from '#features/projects/models.ts';

    import ErrorMessage from '#comp/error-message.svelte';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Card from '#comp/ui/card/index.ts';
    import * as Field from '#comp/ui/field/index.ts';
    import { Input } from '#comp/ui/input/index.ts';
    import { Spinner } from '#comp/ui/spinner/index.ts';
    import { updateProject } from '#features/projects/api.svelte.ts';
    import { type ProjectEventLimitFormData, ProjectEventLimitSchema } from '#features/projects/schemas.ts';
    import { ariaInvalid, getFormErrorMessages, getProblemMessage, mapFieldErrors } from '#features/shared/validation.ts';

    interface Props {
        project: ViewProject;
    }

    let { project }: Props = $props();
    let toastId = $state<number | string>();

    const update = updateProject({
        route: {
            get id() {
                return project.id;
            }
        }
    });

    const form = createForm(() => ({
        defaultValues: {
            max_events_per_month: project.max_events_per_month ?? null
        } as ProjectEventLimitFormData,
        validators: {
            onSubmit: ProjectEventLimitSchema,
            onSubmitAsync: async ({ value }) => {
                toast.dismiss(toastId);
                try {
                    const saved = await update.mutateAsync(value as UpdateProject);
                    // An older API instance ignores the field but still reports success. Keep the edits so they can be saved again.
                    // The API leaves out a limit that is not set.
                    if ((saved.max_events_per_month ?? null) !== value.max_events_per_month) {
                        toastId = toast.error('The project event limit was not saved. Please try again.');
                        return {
                            form: 'The server did not save this limit. It may still be updating, so try again in a few minutes.'
                        };
                    }

                    // An edited form ignores new values, so reset it to keep showing changes made elsewhere.
                    form.reset();
                    toastId = toast.success('Successfully updated the project event limit.');
                    return null;
                } catch (error: unknown) {
                    toastId = toast.error('Error saving the project event limit. Please try again.');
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
        <Card.Title>Project event limit</Card.Title>
        <Card.Description>
            Block this project's events for the rest of the month once it reaches the limit, so it cannot use up the organization's events.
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

            <form.Field name="max_events_per_month">
                {#snippet children(field)}
                    <Field.Field data-invalid={ariaInvalid(field)}>
                        <Field.Label for={field.name}>Maximum events per month</Field.Label>
                        <Input
                            id={field.name}
                            name={field.name}
                            type="number"
                            min="1"
                            step="1"
                            placeholder="No project limit"
                            value={field.state.value}
                            onblur={field.handleBlur}
                            oninput={(event) => field.handleChange(event.currentTarget.value ? event.currentTarget.valueAsNumber : null)}
                            aria-invalid={ariaInvalid(field)}
                            aria-describedby="project-event-limit-help"
                        />
                        <Field.Description id="project-event-limit-help">
                            Leave empty to only use the organization's limit, which always applies.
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
                        Save event limit
                    </Button>
                {/snippet}
            </form.Subscribe>
        </Card.Footer>
    </form>
</Card.Root>
