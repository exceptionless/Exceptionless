<script lang="ts">
    import type { ProblemDetails } from '@foundatiofx/fetchclient';

    import { beforeNavigate, goto } from '$app/navigation';
    import { resolve } from '$app/paths';
    import ChevronDown from '@lucide/svelte/icons/chevron-down';
    import { tick } from 'svelte';
    import { toast } from 'svelte-sonner';

    import type { StackingPreview, StackingPreviewStack, StackingRuleInfo } from '#features/projects/models.ts';

    import { A, Muted } from '#comp/typography/index.ts';
    import * as AlertDialog from '#comp/ui/alert-dialog/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Collapsible from '#comp/ui/collapsible/index.ts';
    import * as Field from '#comp/ui/field/index.ts';
    import { Skeleton } from '#comp/ui/skeleton/index.ts';
    import { Textarea } from '#comp/ui/textarea/index.ts';
    import { getProjectStackingQuery, postProjectStackingTestMutation, putProjectStackingMutation } from '#features/projects/api.svelte.ts';
    import { cn } from '#lib/utils.ts';

    import StackingBuiltInRules from './stacking-built-in-rules.svelte';

    interface Props {
        projectId: string;
    }

    interface StackingDraft {
        disabled: string[];
        rules: string;
    }

    const MAX_EXAMPLES = 5;
    const MAX_STACKS_PER_EXAMPLE = 5;
    const RULES_DOCS_URL = 'https://exceptionless.com/docs/concepts/stacking/#stacking-rules';
    const RULES_PLACEHOLDER = [
        '# Frames: mark library code, or your own code',
        'path:**/legacy/** -> library',
        'namespace:Acme.Plugins -> app',
        '# Group matching errors into one stack',
        'type:TimeoutException message:"*upstream*" -> group upstream-timeout',
        '# Remove variable parts from messages',
        '-> parameterize "tenant *"'
    ].join('\n');

    let { projectId }: Props = $props();

    let rulesDraft = $state<string>();
    let disabledDraft = $state<string[]>();
    let ruleErrors = $state<string[]>([]);
    let rulesInput = $state<HTMLTextAreaElement | null>(null);
    let customizeOpen = $state<boolean>();
    let editorOpen = $state(false);
    // The result of testing the changes before saving them. Undefined when the test could not run.
    let saveCheck = $state<{ draft: StackingDraft; preview?: StackingPreview }>();
    let saveCheckOpen = $state(false);
    let settings = $state<HTMLElement>();
    let testResult = $state<StackingDraft & { preview: StackingPreview }>();
    let testResults = $state<HTMLElement>();
    // Where someone was going when they were asked about their unsaved changes.
    let leavingTo = $state.raw<URL>();

    const route = {
        get id() {
            return projectId;
        }
    };
    const stackingQuery = getProjectStackingQuery({
        route
    });
    const update = putProjectStackingMutation({
        route
    });
    const test = postProjectStackingTestMutation({
        route
    });
    const savedRules = $derived(stackingQuery.data?.rules ?? '');
    const rules = $derived(rulesDraft ?? savedRules);
    const rulesChanged = $derived(rules !== savedRules);
    const savedDisabled = $derived([...(stackingQuery.data?.disabled_rules ?? [])].sort());
    const disabledList = $derived(disabledDraft ?? savedDisabled);
    const disabled = $derived(new Set(disabledList));
    // A project with no rules of its own starts with a prompt instead of an empty textarea.
    const showEditor = $derived(editorOpen || rules !== '');
    // Once the textarea has shown, it stays, even if the text is cleared while editing.
    $effect(() => {
        if (rules !== '') {
            editorOpen = true;
        }
    });
    const isCustomizeOpen = $derived(customizeOpen ?? (countRules(savedRules).own > 0 || savedDisabled.length > 0));
    const disabledChanged = $derived(disabledList.join('\n') !== savedDisabled.join('\n'));
    const changed = $derived(rulesChanged || disabledChanged);
    const testHits = $derived(testResult ? new Map(testResult.preview.rule_hits.map((hit) => [hit.id, hit.events])) : undefined);
    const testIsStale = $derived(!!testResult && (testResult.rules !== rules || testResult.disabled.join('\n') !== disabledList.join('\n')));
    // The project's own rules, by line, with how many tested errors each matched.
    const testedLines = $derived(
        testResult
            ? testResult.rules
                  .split('\n')
                  .map((text, index) => ({
                      hits: testHits?.get(`custom:${index + 1}`) ?? 0,
                      // Rules with a source or level only apply to log messages, which the test doesn't look at.
                      isForLogs: /(^|\s)(source|level):/.test(text),
                      line: index + 1,
                      text: text.trim()
                  }))
                  .filter((line) => line.text.length > 0 && !line.text.startsWith('#'))
            : []
    );
    const testedErrorLines = $derived(testedLines.filter((line) => !line.isForLogs));

    const stacking = $derived(stackingQuery.data);
    // The summary names the platforms the project sends, so most people never need to open the list.
    const platformTitles = $derived(new Map(stacking?.rule_sets.filter((set) => set.name === 'base').map((set) => [set.platform, set.title]) ?? []));
    const usedPlatforms = $derived((stacking?.platforms ?? []).filter((platform) => platformTitles.has(platform)));
    const builtInCount = $derived(
        stacking?.rule_sets
            .filter((set) => usedPlatforms.length === 0 || usedPlatforms.includes(set.platform))
            .reduce((total, set) => total + set.rules.length, 0) ?? 0
    );
    const builtInSummary = $derived.by(() => {
        const rulesText = builtInCount === 1 ? '1 built-in rule' : `${builtInCount.toLocaleString()} built-in rules`;
        if (usedPlatforms.length === 0) {
            return `${rulesText} for ${platformTitles.size} platforms`;
        }

        const titles = usedPlatforms.map((platform) => platformTitles.get(platform)!);
        const list = titles.length === 1 ? titles[0] : `${titles.slice(0, -1).join(', ')} and ${titles.at(-1)}`;
        return `${rulesText} for ${list}`;
    });
    // What the project changed, so it shows without opening the section.
    const customizedSummary = $derived.by(() => {
        const { added, own } = countRules(rules);
        const parts = [];
        if (own > 0) {
            parts.push(own === 1 ? '1 rule of your own' : `${own.toLocaleString()} rules of your own`);
        }

        if (added > 0) {
            parts.push(`${added.toLocaleString()} added for you`);
        }

        if (disabled.size > 0) {
            parts.push(`${disabled.size.toLocaleString()} built-in turned off`);
        }

        return parts.join(', ');
    });

    beforeNavigate((navigation) => {
        if (!changed) {
            return;
        }

        // Closing the tab asks in the browser's own words.
        navigation.cancel();
        if (!navigation.willUnload && navigation.to) {
            leavingTo = navigation.to.url;
        }
    });

    // Adds a rule like the built-in one to the project's rules to edit. The built-in rule keeps applying.
    function addRuleLike(rule: StackingRuleInfo) {
        const comment = rule.comment ? `# ${rule.comment}\n` : '';
        rulesDraft = `${rules.trim() ? `${rules.trimEnd()}\n\n` : ''}${comment}${rule.text}`;
        ruleErrors = [];
        void revealEditor();
        toast.success('Rule added to your stacking rules. Edit it, then save. The built-in rule still applies.');
    }

    // Merging stacks and learning log messages add rules too, each under a comment that says so.
    function countRules(text: string): { added: number; own: number } {
        const lines = text
            .split('\n')
            .map((line) => line.trim())
            .filter(Boolean);
        const added = lines.filter((line, index) => !line.startsWith('#') && lines[index - 1]?.startsWith('# Added ')).length;
        return {
            added,
            own: lines.filter((line) => !line.startsWith('#')).length - added
        };
    }

    async function discardChanges() {
        rulesDraft = undefined;
        disabledDraft = undefined;
        ruleErrors = [];
        // The bar with the Discard button is gone now, so keep focus in the settings.
        await tick();
        settings?.focus({
            preventScroll: true
        });
    }

    function getLineErrors(error: unknown) {
        const problem = error as ProblemDetails;
        return problem?.status === 422 ? [...(problem.errors?.['rules'] ?? []), ...(problem.errors?.['disabled_rules'] ?? [])] : [];
    }

    async function leave() {
        const url = leavingTo;
        await discardChanges();
        if (url) {
            await goto(url);
        }
    }

    // The closing dialog returns focus to the button that opened it, which may be gone or far from the errors.
    function onSaveCheckClosed(event: Event) {
        if (ruleErrors.length > 0) {
            event.preventDefault();
            void revealEditor();
        } else if (!changed) {
            event.preventDefault();
            settings?.focus({
                preventScroll: true
            });
        }
    }

    // Saves the draft that was tested. Anything typed while it saves stays as a draft.
    async function persistRules(draft: StackingDraft) {
        const saveRulesText = draft.rules !== savedRules;
        const saveDisabled = draft.disabled.join('\n') !== savedDisabled.join('\n');
        ruleErrors = [];

        try {
            await update.mutateAsync({
                ...(saveRulesText
                    ? {
                          rules: draft.rules
                      }
                    : {}),
                ...(saveDisabled
                    ? {
                          disabled_rules: draft.disabled
                      }
                    : {})
            });
            if (rulesDraft === draft.rules) {
                rulesDraft = undefined;
            }

            if (disabledDraft?.join('\n') === draft.disabled.join('\n')) {
                disabledDraft = undefined;
            }

            if (!draft.rules.trim() && !saveDisabled) {
                toast.success('Stacking rules removed.');
            } else {
                toast.success('Stacking rules saved. They apply when new events arrive.');
            }
        } catch (error) {
            const lineErrors = getLineErrors(error);
            if (lineErrors.length > 0) {
                showLineErrors(lineErrors);
            } else {
                toast.error('Could not save the stacking rules. Please try again.');
            }
        } finally {
            saveCheckOpen = false;
        }
    }

    async function revealEditor() {
        customizeOpen = true;
        editorOpen = true;
        await tick();
        rulesInput?.focus();
    }

    // Tests the changes against recent errors first, and asks before saving when they would restack some of them.
    async function saveRules() {
        const draft: StackingDraft = {
            disabled: disabledList,
            rules
        };
        ruleErrors = [];
        try {
            const result = await test.mutateAsync({
                disabled_rules: draft.disabled,
                rules: draft.rules
            });
            if (result.events_sampled > 0 && (result.merged_stacks > 0 || result.split_stacks > 0)) {
                saveCheck = {
                    draft,
                    preview: result
                };
                saveCheckOpen = true;
                return;
            }
        } catch (error) {
            const lineErrors = getLineErrors(error);
            if (lineErrors.length > 0) {
                showLineErrors(lineErrors);
                return;
            }

            saveCheck = {
                draft
            };
            saveCheckOpen = true;
            return;
        }

        await persistRules(draft);
    }

    // The errors are listed under the editor, which can be far above the button that was pressed.
    function showLineErrors(errors: string[]) {
        ruleErrors = errors;
        if (!saveCheckOpen) {
            void revealEditor();
        }
    }

    async function testRules() {
        ruleErrors = [];
        const tested = {
            disabled: disabledList,
            rules
        };

        try {
            const preview = await test.mutateAsync({
                disabled_rules: tested.disabled,
                rules: tested.rules
            });
            testResult = {
                ...tested,
                preview
            };
            // The results are below the button, which is often at the end of the screen.
            await tick();
            testResults?.scrollIntoView({
                block: 'nearest'
            });
        } catch (error) {
            const lineErrors = getLineErrors(error);
            if (lineErrors.length > 0) {
                showLineErrors(lineErrors);
            } else {
                toast.error('Could not test the stacking rules. Please try again.');
            }
        }
    }

    function toggleRule(id: string, enabled: boolean) {
        const others = disabledList.filter((other) => other !== id);
        disabledDraft = enabled ? others : [...others, id].sort();
    }
</script>

{#snippet previewSummary(result: StackingPreview)}
    {@const shownMerges = result.merges.slice(0, MAX_EXAMPLES)}
    {@const shownSplits = result.splits.slice(0, MAX_EXAMPLES)}
    <p>
        Your latest {result.events_sampled.toLocaleString()} errors would be in {result.stacks_after.toLocaleString()} stacks instead of
        {result.stacks_before.toLocaleString()}: {result.merged_stacks.toLocaleString()} merged, {result.split_stacks.toLocaleString()} split.
    </p>

    {#if shownMerges.length}
        <div>
            <p class="font-medium">Stacks that would merge</p>
            <ul class="list-disc space-y-1 pl-5" data-slot="stacking-merges">
                {#each shownMerges as group, index (index)}
                    <li>
                        {#each group.slice(0, MAX_STACKS_PER_EXAMPLE) as stack, stackIndex (stack.id)}{#if stackIndex > 0}<span class="text-muted-foreground">
                                    &#32;and&#32;
                                </span>{/if}{@render stackLink(stack)}{/each}{#if group.length > MAX_STACKS_PER_EXAMPLE}<span class="text-muted-foreground">
                                {` and ${(group.length - MAX_STACKS_PER_EXAMPLE).toLocaleString()} more`}
                            </span>{/if}
                    </li>
                {/each}
            </ul>
        </div>
    {/if}

    {#if shownSplits.length}
        <div>
            <p class="font-medium">Stacks that would split</p>
            <ul class="list-disc space-y-1 pl-5" data-slot="stacking-splits">
                {#each shownSplits as split (split.stack.id)}
                    <li>{@render stackLink(split.stack)} into {split.new_stack_count}</li>
                {/each}
            </ul>
        </div>
    {/if}
{/snippet}

{#snippet stackLink(stack: StackingPreviewStack)}
    <A
        href={resolve('/(app)/stack/[stackId=objectid]', {
            stackId: stack.id
        })}
        target="_blank"
    >
        {stack.title || stack.id}
    </A>
{/snippet}

<div bind:this={settings} class="space-y-4 outline-none" data-slot="project-stacking-settings" tabindex="-1">
    {#if stackingQuery.isError && !stacking}
        <div class="flex items-center gap-2">
            <Muted>Could not load the stacking settings.</Muted>
            <Button onclick={() => stackingQuery.refetch()} size="sm" variant="outline">Retry</Button>
        </div>
    {:else if stackingQuery.isPending}
        <div class="space-y-2" data-slot="stacking-loading">
            <Skeleton class="h-5 w-full max-w-2xl" />
            <Skeleton class="h-9 w-full" />
        </div>
    {:else if stacking}
        <Muted>
            Events that are the same problem are grouped into one stack automatically, and the grouping keeps improving without you doing anything. If two
            stacks are the same problem, merge them on the stack itself. New events follow.
        </Muted>

        <Collapsible.Root bind:open={() => isCustomizeOpen, (open) => (customizeOpen = open)} class="rounded-lg border">
            <Collapsible.Trigger
                class="hover:bg-muted/50 focus-visible:ring-ring/50 flex w-full items-center gap-2 rounded-lg px-3 py-2 text-left text-sm font-medium outline-none focus-visible:ring-3"
            >
                <ChevronDown aria-hidden="true" class={cn('size-4 shrink-0 transition-transform', isCustomizeOpen && 'rotate-180')} />
                <span class="flex-1">Stacking Rules</span>
                <span class="text-muted-foreground font-normal">{customizedSummary || builtInSummary}</span>
            </Collapsible.Trigger>
            <Collapsible.Content>
                <div class="space-y-4 border-t p-3">
                    <Field.Field data-invalid={ruleErrors.length > 0 ? true : undefined} data-slot="stacking-rules">
                        {#if showEditor}
                            <Field.Label for="stacking-rules">Your Rules</Field.Label>
                            <Textarea
                                bind:ref={rulesInput}
                                id="stacking-rules"
                                class="max-h-96 min-h-36 overflow-x-auto font-mono"
                                wrap="off"
                                aria-describedby={ruleErrors.length > 0 ? 'stacking-rules-description stacking-rules-errors' : 'stacking-rules-description'}
                                aria-invalid={ruleErrors.length > 0}
                                oninput={(e) => {
                                    rulesDraft = e.currentTarget.value;
                                    ruleErrors = [];
                                }}
                                placeholder={RULES_PLACEHOLDER}
                                rows={6}
                                spellcheck={false}
                                value={rules}
                            />
                        {:else}
                            <p class="text-sm font-medium">Your Rules</p>
                            <div class="flex flex-wrap items-center gap-3" data-slot="stacking-rules-empty">
                                <Muted>No rules of your own yet.</Muted>
                                <Button onclick={revealEditor} size="sm" variant="outline">Add rule</Button>
                            </div>
                        {/if}
                        <Field.Description id="stacking-rules-description">
                            One per line, such as <code>type:TimeoutException -&gt; group timeouts</code> to put errors in one stack, or
                            <code>path:**/vendor/** -&gt; library</code> to skip library code. They come before the built-in rules, and the first match wins.
                            <A href={RULES_DOCS_URL} rel="noopener noreferrer" target="_blank">Learn about stacking rules</A>
                        </Field.Description>
                        <Field.Error
                            id="stacking-rules-errors"
                            errors={ruleErrors.map((message) => ({
                                message
                            }))}
                        />
                    </Field.Field>

                    <div class="space-y-2" data-slot="stacking-built-in">
                        <p class="text-sm font-medium">Built-in Rules</p>
                        <Muted>
                            Exceptionless keeps these up to date, so your project gets every improvement. Turn one off if it groups your events the wrong way.
                        </Muted>
                        <StackingBuiltInRules
                            {disabled}
                            hits={testIsStale ? undefined : testHits}
                            onadd={addRuleLike}
                            ontoggle={toggleRule}
                            platforms={stacking.platforms}
                            ruleSets={stacking.rule_sets}
                        />
                    </div>

                    <div class="flex flex-wrap gap-2">
                        <Button disabled={test.isPending} onclick={testRules} variant="outline">
                            {test.isPending ? 'Testing...' : 'Test on recent errors'}
                        </Button>
                    </div>

                    <p class="sr-only" role="status">
                        {#if testResult && !testIsStale}Rules tested. {testResult.preview.merged_stacks.toLocaleString()} stacks would merge and {testResult.preview.split_stacks.toLocaleString()}
                            would split.{/if}
                    </p>
                    {#if testResult}
                        <!-- The margin leaves room for the bar about unsaved changes. -->
                        <div
                            bind:this={testResults}
                            class="min-w-0 scroll-mt-20 scroll-mb-24 space-y-3 rounded-md border p-3 text-sm wrap-anywhere"
                            data-slot="stacking-test-results"
                        >
                            <p class="font-medium">Test results</p>
                            {#if testIsStale}
                                <Muted>Your rules changed since this test. Test again to see their effect.</Muted>
                            {/if}
                            {#if testResult.preview.events_sampled === 0}
                                <Muted>This project has no recent errors to test against.</Muted>
                            {:else}
                                {@render previewSummary(testResult.preview)}
                                {#if testedErrorLines.length}
                                    <div>
                                        <p class="font-medium">Your rules</p>
                                        <ul class="space-y-1" data-slot="stacking-test-lines">
                                            {#each testedErrorLines as line (line.line)}
                                                <li class="flex items-start justify-between gap-3">
                                                    <code class="min-w-0 font-mono text-xs break-all">{line.text}</code>
                                                    <span class={line.hits > 0 ? 'shrink-0' : 'text-muted-foreground shrink-0'}>
                                                        {#if line.hits > 0}
                                                            {line.hits.toLocaleString()} matched
                                                        {:else}
                                                            No errors
                                                        {/if}
                                                    </span>
                                                </li>
                                            {/each}
                                        </ul>
                                    </div>
                                {/if}
                                {#if testedErrorLines.length < testedLines.length || testedErrorLines.some((line) => line.hits === 0)}
                                    <Muted>Only errors are tested. Your rules also apply to log messages, which aren't counted here.</Muted>
                                {/if}
                            {/if}
                        </div>
                    {/if}
                </div>
            </Collapsible.Content>
        </Collapsible.Root>

        {#if changed}
            <div
                class="bg-background/95 supports-[backdrop-filter]:bg-background/80 sticky bottom-2 z-10 flex flex-wrap items-center justify-between gap-2 rounded-md border p-3 pr-16 shadow-lg backdrop-blur"
                data-slot="stacking-unsaved-bar"
                role="region"
                aria-label="Unsaved stacking changes"
            >
                <span class="text-sm font-medium">You have unsaved stacking changes</span>
                <div class="flex gap-2">
                    <Button disabled={update.isPending || test.isPending} onclick={discardChanges} size="sm" variant="outline">Discard</Button>
                    <Button disabled={update.isPending || test.isPending} onclick={saveRules} size="sm">Save</Button>
                </div>
            </div>
        {/if}
    {/if}
</div>

<AlertDialog.Root bind:open={saveCheckOpen}>
    <AlertDialog.Content class="max-h-[calc(100dvh-2rem)] overflow-y-auto data-[size=default]:sm:max-w-xl" onCloseAutoFocus={onSaveCheckClosed}>
        <AlertDialog.Header>
            <AlertDialog.Title>Save stacking changes?</AlertDialog.Title>
            <AlertDialog.Description>
                {#if saveCheck?.preview}
                    These changes would group some of your recent errors differently. Stacks that become one problem merge when their next event arrives, and
                    you can separate them again. Nothing else moves, and stacks keep their status.
                {:else}
                    We couldn't test these changes against your recent errors, so we can't tell what they will change. You can still save them.
                {/if}
            </AlertDialog.Description>
        </AlertDialog.Header>
        {#if saveCheck?.preview}
            <div class="min-w-0 space-y-3 text-sm wrap-anywhere" data-slot="stacking-save-check">
                {@render previewSummary(saveCheck.preview)}
            </div>
        {/if}
        <AlertDialog.Footer>
            <AlertDialog.Cancel>Cancel</AlertDialog.Cancel>
            <AlertDialog.Action disabled={update.isPending} onclick={() => saveCheck && persistRules(saveCheck.draft)}>Save</AlertDialog.Action>
        </AlertDialog.Footer>
    </AlertDialog.Content>
</AlertDialog.Root>

<AlertDialog.Root bind:open={() => !!leavingTo, (open) => (leavingTo = open ? leavingTo : undefined)}>
    <AlertDialog.Content>
        <AlertDialog.Header>
            <AlertDialog.Title>Leave without saving?</AlertDialog.Title>
            <AlertDialog.Description>Your changes to this project's stacking rules haven't been saved.</AlertDialog.Description>
        </AlertDialog.Header>
        <AlertDialog.Footer>
            <AlertDialog.Cancel>Keep Editing</AlertDialog.Cancel>
            <AlertDialog.Action onclick={leave}>Discard and Leave</AlertDialog.Action>
        </AlertDialog.Footer>
    </AlertDialog.Content>
</AlertDialog.Root>
