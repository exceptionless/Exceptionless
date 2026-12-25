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
    import { Switch } from '#comp/ui/switch/index.ts';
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
            event_sampling_enabled: project.event_sampling_enabled,
            max_events_per_month: project.max_events_per_month ?? null
        } as ProjectEventLimitFormData,
        validators: {
            onSubmit: ProjectEventLimitSchema,
            onSubmitAsync: async ({ value }) => {
                toast.dismiss(toastId);
                // Only send what was edited, because the other setting may have been changed elsewhere.
                const changes = Object.fromEntries(Object.entries(value).filter(([name]) => form.getFieldMeta(name as keyof typeof value)?.isDirty));
                try {
                    await update.mutateAsync(changes as unknown as UpdateProject);
                    // An edited form ignores new values, so reset it to keep showing changes made elsewhere.
                    form.reset();
                    toastId = toast.success('Successfully updated the project event limits.');
                    return null;
                } catch (error: unknown) {
                    toastId = toast.error('Error saving the project event limits. Please try again.');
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
        <Card.Title>Project event limits</Card.Title>
        <Card.Description>Keep this project from using up the events that it shares with the organization's other projects.</Card.Description>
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
                                Events over the limit are blocked for the rest of the month. Leave empty to only use the organization's limit.
                            </Field.Description>
                            <Field.Error errors={mapFieldErrors(field.state.meta.errors)} />
                        </Field.Field>
                    {/snippet}
                </form.Field>

                <form.Field name="event_sampling_enabled">
                    {#snippet children(field)}
                        <Field.Field orientation="horizontal">
                            <Field.Content>
                                <Field.Label for={field.name}>Sample events during spikes</Field.Label>
                                <Field.Description id="project-event-sampling-help">
                                    Leave events for the organization's other projects when this one sends too many. In each five-minute window, this project
                                    stores everything until it has used half of the organization's events, then 1 in 20 events up to three quarters. The rest
                                    are blocked and cannot be recovered. Sampling never blocks new stacks, regressions, critical events or session events.
                                </Field.Description>
                            </Field.Content>
                            <Switch
                                id={field.name}
                                checked={field.state.value}
                                onCheckedChange={(checked) => field.handleChange(checked)}
                                aria-describedby="project-event-sampling-help"
                            />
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
                        Save event limits
                    </Button>
                {/snippet}
            </form.Subscribe>
        </Card.Footer>
    </form>
</Card.Root>
