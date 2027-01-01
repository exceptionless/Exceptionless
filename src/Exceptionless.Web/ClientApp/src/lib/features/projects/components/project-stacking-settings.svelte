<script lang="ts">
    import type { ProblemDetails } from '@foundatiofx/fetchclient';

    import { resolve } from '$app/paths';
    import { tick } from 'svelte';
    import { toast } from 'svelte-sonner';

    import type { StackingPreview, StackingPreviewStack, StackingRuleInfo, StackingRuleSetInfo } from '#features/projects/models.ts';

    import { A, Large, Muted } from '#comp/typography/index.ts';
    import * as AlertDialog from '#comp/ui/alert-dialog/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Dialog from '#comp/ui/dialog/index.ts';
    import * as Field from '#comp/ui/field/index.ts';
    import { Skeleton } from '#comp/ui/skeleton/index.ts';
    import { Textarea } from '#comp/ui/textarea/index.ts';
    import {
        getProjectStackingPreviewQuery,
        getProjectStackingQuery,
        postProjectStackingTestMutation,
        putProjectStackingMutation
    } from '#features/projects/api.svelte.ts';
    import {
        appendOverride,
        appendRule,
        type ChangedBuiltInRule,
        formatRuleRef,
        getChangedBuiltInRules,
        getOverriddenRuleIds,
        type RenamedRules,
        replaceOverride,
        resolveRuleId
    } from '#features/projects/stacking-rules.ts';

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
    const PLATFORM_AWARE_VERSION = 2;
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

    let targetVersion = $state<number>();
    let open = $state(false);
    let rulesDraft = $state<string>();
    let disabledDraft = $state<string[]>();
    let ruleErrors = $state<string[]>([]);
    let versionSummary = $state<HTMLElement>();
    let rulesInput = $state<HTMLTextAreaElement | null>(null);
    let showBuiltIn = $state(false);
    let editorOpen = $state(false);
    // The result of testing the changes before saving them. Undefined when the test could not run.
    let saveCheck = $state<{ draft: StackingDraft; preview?: StackingPreview }>();
    let saveCheckOpen = $state(false);
    let settings = $state<HTMLElement>();
    let testResult = $state<StackingDraft & { preview: StackingPreview }>();

    const route = {
        get id() {
            return projectId;
        }
    };
    const stackingQuery = getProjectStackingQuery({
        route
    });
    const previewQuery = getProjectStackingPreviewQuery({
        route,
        version: () => (open ? targetVersion : undefined)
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
    // Ids saved before a built-in rule changed still apply to it, so everything below works with current ids.
    const renamed = $derived<RenamedRules>(stackingQuery.data?.renamed_rules ?? {});
    const disabled = $derived(new Set(disabledList.map((id) => resolveRuleId(id, renamed)).filter((id) => id !== null)));
    const overridden = $derived(
        new Set(
            getOverriddenRuleIds(rules)
                .map((id) => resolveRuleId(id, renamed))
                .filter((id) => id !== null)
        )
    );
    // The current revision of each built-in rule. Saved references to a rule are `id@revision`.
    const revisions = $derived(new Map(stackingQuery.data?.rule_sets.flatMap((set) => set.rules.map((rule) => [rule.id, rule.revision] as const))));
    // A project with no rules of its own starts with a prompt instead of an empty textarea.
    const showEditor = $derived(editorOpen || rules !== '');
    // Once the textarea has shown, it stays, even if the text is cleared while editing.
    $effect(() => {
        if (rules !== '') {
            editorOpen = true;
        }
    });
    const changedRules = $derived(getChangedBuiltInRules(disabledList, rules, renamed, revisions));
    const changedIds = $derived(new Set(changedRules.map((change) => change.currentId).filter((id) => id !== null)));
    const builtInText = $derived(
        new Map(
            stackingQuery.data?.rule_sets.flatMap((set) => [[set.id, `${set.title} rules`] as const, ...set.rules.map((rule) => [rule.id, rule.text] as const)])
        )
    );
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
                      line: index + 1,
                      text: text.trim()
                  }))
                  .filter((line) => line.text.length > 0 && !line.text.startsWith('#'))
            : []
    );

    const stacking = $derived(stackingQuery.data);
    const current = $derived(stacking?.versions.find((v) => v.version === stacking.version));
    const target = $derived(stacking?.versions.find((v) => v.version === targetVersion));
    const canUpgrade = $derived(!!stacking && stacking.version < stacking.latest_version);
    const notificationsHeldUntil = $derived(
        stacking?.notifications_held_until_utc
            ? new Date(stacking.notifications_held_until_utc).toLocaleString(undefined, {
                  dateStyle: 'long',
                  timeStyle: 'short'
              })
            : undefined
    );
    const preview = $derived(previewQuery.data);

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
            return `Using ${rulesText} for ${platformTitles.size} platforms.`;
        }

        const titles = usedPlatforms.map((platform) => platformTitles.get(platform)!);
        const list = titles.length === 1 ? titles[0] : `${titles.slice(0, -1).join(', ')} and ${titles.at(-1)}`;
        return `Using ${rulesText} for ${list}.`;
    });
    const customizedSummary = $derived.by(() => {
        const parts = [];
        if (disabled.size > 0) {
            parts.push(`${disabled.size} turned off`);
        }

        if (overridden.size > 0) {
            parts.push(`${overridden.size} replaced`);
        }

        return parts.join(', ');
    });

    // Adds a rule like the built-in one to the project's rules to edit. The built-in rule keeps applying.
    function addRuleLike(rule: StackingRuleInfo) {
        rulesDraft = appendRule(rules, rule.text, rule.comment);
        ruleErrors = [];
        void revealEditor();
        toast.success('Rule added to your stacking rules. Edit it, then save. The built-in rule still applies.');
    }

    async function confirm() {
        if (targetVersion === undefined) {
            return;
        }

        try {
            await update.mutateAsync({
                version: targetVersion
            });
            toast.success(`Stacking upgraded to ${target?.name ?? `version ${targetVersion}`}.`);
            open = false;
            // The upgrade button is gone now, so keep focus on the version it upgraded to.
            versionSummary?.focus();
        } catch {
            toast.error('Could not upgrade the stacking version. Please try again.');
        }
    }

    function describeChange(change: ChangedBuiltInRule) {
        const name = change.currentId ? (builtInText.get(change.currentId) ?? change.currentId) : change.savedId;
        if (!change.currentId) {
            return `The built-in rule you ${change.kind === 'off' ? 'turned off' : 'replaced'} (${change.savedId}) was removed.`;
        }

        return `${name} changed since you ${change.kind === 'off' ? 'turned it off' : 'replaced it'}.`;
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

    // Acknowledging a change points the saved reference at the rule's current id and revision, so it stops showing as changed.
    function keepChange(change: ChangedBuiltInRule) {
        if (change.kind === 'off') {
            const others = disabledList.filter((ref) => ref !== change.savedRef);
            const alreadyOff = change.currentId !== null && others.some((ref) => resolveRuleId(ref, renamed) === change.currentId);
            disabledDraft = (change.currentRef && !alreadyOff ? [...others, change.currentRef] : others).sort();
        } else {
            rulesDraft = replaceOverride(rules, change.savedRef, change.currentRef);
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
            } else if (stacking && stacking.version < PLATFORM_AWARE_VERSION) {
                toast.success('Stacking rules saved. They take effect after you upgrade stacking.');
            } else {
                toast.success('Stacking rules saved. They apply to new events.');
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

    // Replacing a built-in rule copies it into the project's rules, where it takes the built-in rule's place.
    function replaceRule(rule: StackingRuleInfo, ruleSet: StackingRuleSetInfo) {
        rulesDraft = appendOverride(rules, formatRuleRef(rule.id, rule.revision), rule.text);
        ruleErrors = [];
        void revealEditor();
        toast.success(`Rule copied to your stacking rules. Your version replaces the built-in ${ruleSet.title} rule.`);
    }

    async function revealEditor() {
        editorOpen = true;
        await tick();
        rulesInput?.focus();
    }

    function review() {
        if (!stacking) {
            return;
        }

        targetVersion = stacking.latest_version;
        open = true;
    }

    // Tests the changes against recent errors first, and asks before saving when they would restack some of them.
    async function saveRules() {
        const draft: StackingDraft = {
            disabled: disabledList,
            rules
        };
        ruleErrors = [];
        if (stacking && stacking.version >= PLATFORM_AWARE_VERSION) {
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
        } catch (error) {
            const lineErrors = getLineErrors(error);
            if (lineErrors.length > 0) {
                showLineErrors(lineErrors);
            } else {
                toast.error('Could not test the stacking rules. Please try again.');
            }
        }
    }

    // Turning a rule off saves `id@revision`, so a later change to the rule is noticed. Sets are saved by id.
    function toggleRule(id: string, enabled: boolean) {
        const others = disabledList.filter((ref) => resolveRuleId(ref, renamed) !== id);
        disabledDraft = enabled ? others : [...others, formatRuleRef(id, revisions.get(id))].sort();
    }
</script>

{#snippet previewSummary(result: StackingPreview)}
    {@const shownMerges = result.merges.slice(0, MAX_EXAMPLES)}
    {@const shownSplits = result.splits.slice(0, MAX_EXAMPLES)}
    <p>
        Sampled {result.events_sampled.toLocaleString()} events. Stacks: {result.stacks_before.toLocaleString()} to
        {result.stacks_after.toLocaleString()}. {result.merged_stacks.toLocaleString()} merged, {result.split_stacks.toLocaleString()} split.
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
    <Large>Stacking Version</Large>
    {#if stackingQuery.isError && !stacking}
        <div class="flex items-center gap-2">
            <Muted>Could not load the stacking version.</Muted>
            <Button onclick={() => stackingQuery.refetch()} size="sm" variant="outline">Retry</Button>
        </div>
    {:else if stackingQuery.isPending}
        <div class="space-y-2" data-slot="stacking-loading">
            <Skeleton class="h-5 w-full max-w-2xl" />
            <Skeleton class="h-8 w-36" />
            <Large class="block">Stacking Rules</Large>
            <Skeleton class="h-36 w-full" />
        </div>
    {:else if stacking}
        <div bind:this={versionSummary} class="outline-none" tabindex="-1">
            <Muted>
                <span class="text-foreground font-medium">
                    {current?.name ?? `Version ${stacking.version}`}
                </span>{#if current?.description}{`: ${current.description}`}{/if}
            </Muted>
        </div>
        {#if canUpgrade}
            <Muted>
                Platform-aware stacking parses stack traces on the server and groups errors by where they happened in your code, so stacks survive new builds
                and deploys.
            </Muted>
        {/if}

        {#if notificationsHeldUntil}
            <Muted data-slot="stacking-notification-hold">
                {`Stacking was upgraded recently, so errors you already had are starting new stacks. Until ${notificationsHeldUntil}, new stacks don't send new error notifications.`}
            </Muted>
        {/if}

        {#if canUpgrade}
            <div class="flex flex-wrap items-center gap-3">
                <Button aria-describedby={changed ? 'stacking-upgrade-blocked' : undefined} disabled={changed} onclick={review} variant="outline">
                    Upgrade stacking
                </Button>
                {#if changed}
                    <Muted id="stacking-upgrade-blocked">Save or discard your changes to upgrade.</Muted>
                {/if}
            </div>
        {/if}

        <Field.Field data-invalid={ruleErrors.length > 0 ? true : undefined} data-slot="stacking-rules">
            {#if showEditor}
                <Field.Label class="text-lg font-semibold" for="stacking-rules">Stacking Rules</Field.Label>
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
                <Large>Stacking Rules</Large>
                <div class="flex flex-wrap items-center gap-3" data-slot="stacking-rules-empty">
                    <Muted>No rules of your own yet.</Muted>
                    <Button onclick={revealEditor} size="sm" variant="outline">Add rule</Button>
                </div>
            {/if}
            <Field.Description id="stacking-rules-description">
                One rule per line, written as matchers, then -&gt; and an action; lines starting with # are comments, except "# overrides", which names the
                built-in rule yours replaces. Your rules come before the built-in rules, and the first rule that matches wins. Rules change how new events are
                grouped into stacks; existing stacks are not changed.
                <A href={RULES_DOCS_URL} rel="noopener noreferrer" target="_blank">Learn about stacking rules</A>
            </Field.Description>
            <Field.Error
                id="stacking-rules-errors"
                errors={ruleErrors.map((message) => ({
                    message
                }))}
            />
            {#if stacking.version < PLATFORM_AWARE_VERSION}
                <Muted data-slot="stacking-rules-note">Rules only apply to Platform-aware stacking. Upgrade stacking for them to take effect.</Muted>
            {/if}
        </Field.Field>

        <div class="space-y-2" data-slot="stacking-built-in">
            <Large class="block">Built-in Rules</Large>
            <Muted>
                Exceptionless maintains rules for the frameworks and libraries on each platform and improves them over time. Your project gets every improvement
                automatically, except for rules you turn off or replace.
            </Muted>
            <div class="flex flex-wrap items-center gap-x-3 gap-y-1 text-sm" data-slot="stacking-built-in-summary">
                <span>{builtInSummary}</span>
                {#if customizedSummary}
                    <span class="text-muted-foreground">{customizedSummary}</span>
                {/if}
                <Button aria-expanded={showBuiltIn} class="h-auto px-0" onclick={() => (showBuiltIn = !showBuiltIn)} variant="link">
                    {showBuiltIn ? 'Hide built-in rules' : 'Show built-in rules'}
                </Button>
            </div>
            {#if changedRules.length}
                <ul class="space-y-2 rounded-md border p-3 text-sm" data-slot="stacking-changed-rules">
                    {#each changedRules as change (`${change.kind}:${change.savedRef}`)}
                        <li class="flex flex-wrap items-center justify-between gap-2">
                            <span class="min-w-0 break-all">{describeChange(change)}</span>
                            <Button class="h-7 shrink-0 px-2 text-xs" onclick={() => keepChange(change)} size="sm" variant="outline">
                                {!change.currentId ? 'Dismiss' : change.kind === 'off' ? 'Keep it off' : 'Keep my replacement'}
                            </Button>
                        </li>
                    {/each}
                </ul>
            {/if}
            {#if showBuiltIn}
                <StackingBuiltInRules
                    changed={changedIds}
                    {disabled}
                    hits={testIsStale ? undefined : testHits}
                    onadd={addRuleLike}
                    onreplace={replaceRule}
                    ontoggle={toggleRule}
                    {overridden}
                    platforms={stacking.platforms ?? []}
                    ruleSets={stacking.rule_sets}
                />
            {/if}
        </div>

        <div class="flex flex-wrap gap-2">
            <Button disabled={test.isPending} onclick={testRules} variant="outline">{test.isPending ? 'Testing...' : 'Test rules'}</Button>
            <Button disabled={!changed || update.isPending || test.isPending} onclick={saveRules}>Save rules</Button>
        </div>

        <p class="sr-only" role="status">
            {#if testResult && !testIsStale}Rules tested. {testResult.preview.merged_stacks.toLocaleString()} stacks would merge and {testResult.preview.split_stacks.toLocaleString()}
                would split.{/if}
        </p>
        {#if testResult}
            <div class="min-w-0 space-y-3 rounded-md border p-3 text-sm wrap-anywhere" data-slot="stacking-test-results">
                <p class="font-medium">Test results</p>
                {#if testIsStale}
                    <Muted>Your rules changed since this test. Test again to see their effect.</Muted>
                {/if}
                {#if testResult.preview.events_sampled === 0}
                    <Muted>This project has no recent errors to test against.</Muted>
                {:else}
                    {@render previewSummary(testResult.preview)}
                    {#if testedLines.length}
                        <div>
                            <p class="font-medium">Your rules</p>
                            <ul class="space-y-1" data-slot="stacking-test-lines">
                                {#each testedLines as line (line.line)}
                                    <li class="flex items-start justify-between gap-3">
                                        <code class="min-w-0 font-mono text-xs break-all">{line.text}</code>
                                        <span class={line.hits > 0 ? 'shrink-0' : 'text-muted-foreground shrink-0'}>
                                            {line.hits > 0 ? `${line.hits.toLocaleString()} matched` : 'No matches'}
                                        </span>
                                    </li>
                                {/each}
                            </ul>
                        </div>
                    {/if}
                {/if}
            </div>
        {/if}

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
                    Tested against your recent errors, these changes would restack some of them. New events use the new rules; existing stacks are not changed.
                    Errors that move to a new stack start open, even if their old stack was ignored, snoozed, fixed or discarded. Errors that move to an
                    existing stack take that stack's status.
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

<Dialog.Root bind:open>
    <Dialog.Content class="max-h-[calc(100dvh-2rem)] overflow-y-auto sm:max-w-xl">
        <Dialog.Header>
            <Dialog.Title>Upgrade to {target?.name ?? `version ${targetVersion}`} stacking</Dialog.Title>
            <Dialog.Description>
                This restacks up to 1,000 of your most recent errors with the new version to show what would change. Nothing changes until you confirm. After
                the upgrade, new errors go into new stacks that keep the old stack's status, critical flag and references. New stacks don't send new error
                notifications for a day. You can't go back to an earlier version. If you're also updating your Exceptionless clients, upgrade stacking first.
            </Dialog.Description>
        </Dialog.Header>

        <div class="min-w-0 space-y-3 text-sm wrap-anywhere" data-slot="stacking-preview">
            {#if stacking?.upgrade_rules}
                <div class="min-w-0 space-y-1" data-slot="stacking-upgrade-rules">
                    <p class="font-medium">Your Common Methods setting becomes these stacking rules</p>
                    <pre class="bg-muted overflow-x-auto rounded-md p-2 font-mono text-xs">{stacking.upgrade_rules}</pre>
                </div>
            {/if}
            <Muted>Your User Namespaces setting, if you set one, keeps applying.</Muted>
            <Muted>Log messages will stack by message instead of by source, and 404s by path without ids. The preview covers errors only.</Muted>
            {#if previewQuery.isPending}
                <Muted>Loading preview...</Muted>
            {:else if previewQuery.isError}
                <Muted>Could not load the preview. You can still upgrade.</Muted>
            {:else if preview?.events_sampled === 0}
                <Muted>This project has no recent errors to preview.</Muted>
            {:else if preview}
                {@render previewSummary(preview)}
            {/if}
        </div>

        <Dialog.Footer>
            <Button onclick={() => (open = false)} variant="outline">Cancel</Button>
            <Button disabled={update.isPending} onclick={confirm}>Upgrade</Button>
        </Dialog.Footer>
    </Dialog.Content>
</Dialog.Root>
