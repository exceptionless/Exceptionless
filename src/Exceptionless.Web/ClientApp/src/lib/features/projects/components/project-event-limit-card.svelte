<script lang="ts">
    import { createForm } from '@tanstack/svelte-form';
    import { toast } from 'svelte-sonner';

    import type { ProjectIngestLimit, ViewProject } from '#features/projects/models.ts';

    import ErrorMessage from '#comp/error-message.svelte';
    import Number from '#comp/formatters/number.svelte';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Card from '#comp/ui/card/index.ts';
    import * as Field from '#comp/ui/field/index.ts';
    import { Input } from '#comp/ui/input/index.ts';
    import * as Select from '#comp/ui/select/index.ts';
    import { Spinner } from '#comp/ui/spinner/index.ts';
    import { updateProject } from '#features/projects/api.svelte.ts';
    import { ProjectIngestLimitType } from '#features/projects/models.ts';
    import { type ProjectEventLimitFormData, ProjectEventLimitSchema } from '#features/projects/schemas.ts';
    import { ariaInvalid, getFormErrorMessages, getProblemMessage, mapFieldErrors } from '#features/shared/validation.ts';

    interface Props {
        hasOrganizationLimit: boolean;
        project: ViewProject;
    }

    let { hasOrganizationLimit, project }: Props = $props();
    let toastId = $state<number | string>();

    const limitTypes = {
        fixed: 'Fixed number of events',
        none: 'No project limit',
        percent: 'Percentage of organization allowance'
    };

    const update = updateProject({
        route: {
            get id() {
                return project.id;
            }
        }
    });

    function toFormData(limit?: null | ProjectIngestLimit): ProjectEventLimitFormData {
        if (!limit) {
            return {
                type: 'none',
                value: ''
            };
        }

        return limit.type === ProjectIngestLimitType.Fixed
            ? {
                  type: 'fixed',
                  value: String(limit.fixed_limit ?? '')
              }
            : {
                  type: 'percent',
                  value: String(limit.percent_of_organization_limit ?? '')
              };
    }

    function toIngestLimit({ type, value }: ProjectEventLimitFormData): null | ProjectIngestLimit {
        switch (type) {
            case 'fixed':
                return {
                    fixed_limit: +value,
                    type: ProjectIngestLimitType.Fixed
                };
            case 'none':
                return null;
            case 'percent':
                return {
                    percent_of_organization_limit: +value,
                    type: ProjectIngestLimitType.PercentOfOrganizationLimit
                };
        }
    }

    const form = createForm(() => ({
        defaultValues: toFormData(project.ingest_limit),
        validators: {
            onSubmit: ProjectEventLimitSchema,
            onSubmitAsync: async ({ value }) => {
                toast.dismiss(toastId);
                try {
                    await update.mutateAsync({
                        ingest_limit: toIngestLimit(value)
                    });
                    // An edited form ignores new values, so reset it to keep showing changes made elsewhere.
                    form.reset();
                    toastId = toast.success('Successfully updated project event limit.');
                    return null;
                } catch (error: unknown) {
                    toastId = toast.error('Error saving project event limit. Please try again.');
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
            {#if project.effective_ingest_limit != null}
                This project accepts up to <Number value={project.effective_ingest_limit} /> events a month. Events over the limit are blocked.
            {:else}
                Stop this project from using more than its share of the organization's monthly events. Events over the limit are blocked.
            {/if}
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

            <Field.Group>
                <form.Field name="type">
                    {#snippet children(field)}
                        <Field.Field>
                            <Field.Label for={field.name}>Limit type</Field.Label>
                            <Select.Root
                                type="single"
                                value={field.state.value}
                                onValueChange={(value) => {
                                    field.handleChange(value as ProjectEventLimitFormData['type']);
                                    form.setFieldValue('value', '');
                                }}
                            >
                                <Select.Trigger id={field.name} class="w-full">{limitTypes[field.state.value]}</Select.Trigger>
                                <Select.Content>
                                    <Select.Item value="none">{limitTypes.none}</Select.Item>
                                    <Select.Item value="fixed">{limitTypes.fixed}</Select.Item>
                                    <Select.Item value="percent" disabled={!hasOrganizationLimit}>{limitTypes.percent}</Select.Item>
                                </Select.Content>
                            </Select.Root>
                        </Field.Field>
                    {/snippet}
                </form.Field>

                <form.Subscribe selector={(state) => state.values.type}>
                    {#snippet children(type)}
                        {#if type !== 'none'}
                            <form.Field name="value">
                                {#snippet children(field)}
                                    <Field.Field data-invalid={ariaInvalid(field)}>
                                        <Field.Label for={field.name}>{type === 'fixed' ? 'Events per month' : 'Percentage'}</Field.Label>
                                        <Input
                                            id={field.name}
                                            name={field.name}
                                            inputmode={type === 'fixed' ? 'numeric' : 'decimal'}
                                            value={field.state.value}
                                            onblur={field.handleBlur}
                                            oninput={(event) => field.handleChange(event.currentTarget.value)}
                                            aria-invalid={ariaInvalid(field)}
                                        />
                                        <Field.Error errors={mapFieldErrors(field.state.meta.errors)} />
                                    </Field.Field>
                                {/snippet}
                            </form.Field>
                        {/if}
                    {/snippet}
                </form.Subscribe>
            </Field.Group>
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
