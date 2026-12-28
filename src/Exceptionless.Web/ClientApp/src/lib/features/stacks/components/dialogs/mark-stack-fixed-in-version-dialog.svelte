<script lang="ts">
    import { ProblemDetails } from '@foundatiofx/fetchclient';
    import Documentation from '@lucide/svelte/icons/help-circle';
    import { createForm } from '@tanstack/svelte-form';
    import { debounce } from 'throttle-debounce';

    import ErrorMessage from '#comp/error-message.svelte';
    import Number from '#comp/formatters/number.svelte';
    import { A, P } from '#comp/typography/index.ts';
    import * as AlertDialog from '#comp/ui/alert-dialog/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Field from '#comp/ui/field/index.ts';
    import { Input } from '#comp/ui/input/index.ts';
    import { getFormErrorMessages, mapFieldErrors, problemDetailsToFormErrors } from '#shared/validation.ts';

    import { type FixedInVersionFormData, FixedInVersionSchema } from '../../schemas';
    import StackEventScopeNote from './stack-event-scope-note.svelte';

    interface Props {
        count?: number;
        /** The action was started from the events list, so it reaches events beyond the selection. */
        fromEvents?: boolean;
        /** The action runs against everything matching the current filter; the count is an estimate. */
        matchingFilter?: boolean;
        open: boolean;
        save: (version?: string) => Promise<void>;
        /** How many events are selected, when the action runs on the stacks of selected events. */
        selectedEventCount?: number;
        stackTitle?: string;
    }

    let { count = 1, fromEvents = false, matchingFilter = false, open = $bindable(), save, selectedEventCount, stackTitle }: Props = $props();

    const form = createForm(() => ({
        defaultValues: {
            version: ''
        } as FixedInVersionFormData,
        validators: {
            onSubmit: FixedInVersionSchema,
            onSubmitAsync: async ({ value }) => {
                try {
                    updateVersionToSemanticVersion();
                    await save(value.version || undefined);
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

    $effect(() => {
        if (open) {
            form.reset();
        }
    });

    const debouncedUpdateVersionToSemanticVersion = debounce(1000, updateVersionToSemanticVersion);
    function updateVersionToSemanticVersion() {
        const version = form.state.values.version;
        const isVersionRegex = /^(\d+)\.(\d+)\.?(\d+)?\.?(\d+)?$/;
        if (!version || !isVersionRegex.test(version)) {
            return;
        }

        let transformedInput = '';
        const isTwoPartVersion = /^(\d+)\.(\d+)$/;
        const isFourPartVersion = /^(\d+)\.(\d+)\.(\d+)\.(\d+)$/;
        if (isTwoPartVersion.test(version)) {
            transformedInput = version.replace(isTwoPartVersion, '$1.$2.0');
        } else if (isFourPartVersion.test(version)) {
            transformedInput = version.replace(isFourPartVersion, '$1.$2.$3-$4');
        }

        if (transformedInput !== '') {
            form.setFieldValue('version', transformedInput);
        }
    }
</script>

<AlertDialog.Root bind:open>
    <AlertDialog.Content class="sm:max-w-[425px]">
        <form
            onsubmit={(e) => {
                e.preventDefault();
                e.stopPropagation();
                form.handleSubmit();
            }}
        >
            <AlertDialog.Header>
                <AlertDialog.Title>
                    {#if matchingFilter}
                        Mark Matching Stacks As Fixed
                    {:else if count === 1}
                        Mark Stack As Fixed
                    {:else}
                        Mark <Number value={count} /> Stacks As Fixed
                    {/if}
                </AlertDialog.Title>
                <AlertDialog.Description>
                    {#if stackTitle}<strong>{stackTitle}</strong><br />{/if}
                    {#if matchingFilter && count > 0}
                        ~<Number value={count} />
                        {count === 1 ? 'stack matches' : 'stacks match'} this filter. The final count may differ.
                    {/if}
                    Marks
                    {#if matchingFilter && count === 0}
                        the matching stacks
                    {:else if count === 1}
                        the stack
                    {:else}
                        <Number value={count} /> stacks
                    {/if}
                    as fixed. This will also prevent error occurrences from being displayed in the dashboard.
                </AlertDialog.Description>
            </AlertDialog.Header>

            {#if fromEvents}
                <StackEventScopeNote {matchingFilter} {selectedEventCount} stackCount={count} />
            {/if}

            <form.Subscribe selector={(state) => state.errors}>
                {#snippet children(errors)}
                    <ErrorMessage message={getFormErrorMessages(errors)}></ErrorMessage>
                {/snippet}
            </form.Subscribe>

            <P class="pb-4">
                <strong>Optional:</strong> Please enter the version in which
                {#if count === 1}
                    the stack has
                {:else}
                    these stacks have
                {/if}
                been fixed. Any submitted occurrences with a lower version will not cause a regression.
                <A class="inline-flex" href="https://exceptionless.com/docs/versioning/" target="_blank" title="Versioning Documentation"><Documentation /></A>
            </P>

            <form.Field name="version">
                {#snippet children(field)}
                    <Field.Field class="pb-4" data-invalid={field.state.meta.errors.length > 0 ? true : undefined}>
                        <Field.Label for={field.name}>Version</Field.Label>
                        <Input
                            id={field.name}
                            name={field.name}
                            type="text"
                            placeholder="Optional Semantic Version (Example: 1.2.3)"
                            value={field.state.value}
                            onblur={field.handleBlur}
                            oninput={(e) => {
                                field.handleChange(e.currentTarget.value);
                                debouncedUpdateVersionToSemanticVersion();
                            }}
                            aria-invalid={field.state.meta.errors.length > 0 ? true : undefined}
                        />
                        <Field.Error errors={mapFieldErrors(field.state.meta.errors)} />
                    </Field.Field>
                {/snippet}
            </form.Field>

            <form.Subscribe selector={(state) => state.isSubmitting}>
                {#snippet children(submitting)}
                    <AlertDialog.Footer>
                        <AlertDialog.Cancel type="button" disabled={submitting}>Cancel</AlertDialog.Cancel>
                        <Button type="submit" disabled={submitting}>
                            {#if matchingFilter}
                                Mark Matching Stacks Fixed
                            {:else}
                                Mark
                                {#if count === 1}
                                    Stack
                                {:else}
                                    <Number value={count} /> Stacks
                                {/if}
                                Fixed
                            {/if}
                        </Button>
                    </AlertDialog.Footer>
                {/snippet}
            </form.Subscribe>
        </form>
    </AlertDialog.Content>
</AlertDialog.Root>
