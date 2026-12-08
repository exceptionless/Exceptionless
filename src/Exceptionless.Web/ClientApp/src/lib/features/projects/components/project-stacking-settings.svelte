<script lang="ts">
    import type { ProblemDetails } from '@foundatiofx/fetchclient';

    import { resolve } from '$app/paths';
    import { toast } from 'svelte-sonner';

    import type { StackingPreview, StackingPreviewStack, StackingRuleInfo, StackingRuleSetInfo } from '#features/projects/models.ts';

    import { A, Large, Muted } from '#comp/typography/index.ts';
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
        type ChangedBuiltInRule,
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

    const MAX_EXAMPLES = 5;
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
    let testResult = $state<{ disabled: string[]; preview: StackingPreview; rules: string }>();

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
    const changedRules = $derived(getChangedBuiltInRules(disabledList, rules, renamed));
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
            parts.push(`${overridden.size} overridden`);
        }

        return parts.join(', ');
    });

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
            return `The built-in rule you ${change.kind === 'off' ? 'turned off' : 'overrode'} (${change.savedId}) was removed.`;
        }

        return `${name} changed since you ${change.kind === 'off' ? 'turned it off' : 'overrode it'}.`;
    }

    function getLineErrors(error: unknown) {
        const problem = error as ProblemDetails;
        return problem?.status === 422 ? [...(problem.errors?.['rules'] ?? []), ...(problem.errors?.['disabled_rules'] ?? [])] : [];
    }

    // Acknowledging a change points the saved id at the rule's current one, so it stops showing as changed.
    function keepChange(change: ChangedBuiltInRule) {
        if (change.kind === 'off') {
            const others = disabledList.filter((id) => id !== change.savedId);
            disabledDraft = (change.currentId && !others.includes(change.currentId) ? [...others, change.currentId] : others).sort();
        } else {
            rulesDraft = replaceOverride(rules, change.savedId, change.currentId);
        }
    }

    // Overriding a built-in rule copies it into the project's rules, where it replaces the built-in one.
    function overrideRule(rule: StackingRuleInfo, ruleSet: StackingRuleSetInfo) {
        rulesDraft = appendOverride(rules, rule.id, rule.text);
        ruleErrors = [];
        rulesInput?.focus();
        toast.success(`Rule copied to your stacking rules. Your version replaces the built-in ${ruleSet.title} rule.`);
    }

    function review() {
        if (!stacking) {
            return;
        }

        targetVersion = stacking.latest_version;
        open = true;
    }

    async function saveRules() {
        ruleErrors = [];

        try {
            await update.mutateAsync({
                ...(rulesChanged
                    ? {
                          rules
                      }
                    : {}),
                ...(disabledChanged
                    ? {
                          disabled_rules: disabledList
                      }
                    : {})
            });
            rulesDraft = undefined;
            disabledDraft = undefined;
            if (!rules.trim() && !disabledChanged) {
                toast.success('Stacking rules removed.');
            } else if (stacking && stacking.version < PLATFORM_AWARE_VERSION) {
                toast.success('Stacking rules saved. They take effect after you upgrade stacking.');
            } else {
                toast.success('Stacking rules saved. They apply to new events.');
            }
        } catch (error) {
            const lineErrors = getLineErrors(error);
            if (lineErrors.length > 0) {
                ruleErrors = lineErrors;
            } else {
                toast.error('Could not save the stacking rules. Please try again.');
            }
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
                ruleErrors = lineErrors;
            } else {
                toast.error('Could not test the stacking rules. Please try again.');
            }
        }
    }

    function toggleRule(id: string, enabled: boolean) {
        const others = disabledList.filter((disabledId) => resolveRuleId(disabledId, renamed) !== id);
        disabledDraft = enabled ? others : [...others, id].sort();
    }
</script>

{#snippet previewSummary(result: StackingPreview, verb: string)}
    {@const shownMerges = result.merges.slice(0, MAX_EXAMPLES)}
    {@const shownSplits = result.splits.slice(0, MAX_EXAMPLES)}
    <p>
        Sampled {result.events_sampled.toLocaleString()} events. Stacks: {result.stacks_before.toLocaleString()} to
        {result.stacks_after.toLocaleString()}. {result.merged_stacks.toLocaleString()} merged, {result.split_stacks.toLocaleString()} split.
    </p>

    {#if shownMerges.length}
        <div>
            <p class="font-medium">Stacks that {verb} merge</p>
            <ul class="list-disc space-y-1 pl-5" data-slot="stacking-merges">
                {#each shownMerges as group, index (index)}
                    <li>
                        {#each group as stack, stackIndex (stack.id)}{#if stackIndex > 0}<span class="text-muted-foreground">&#32;and&#32;</span
                                >{/if}{@render stackLink(stack)}{/each}
                    </li>
                {/each}
            </ul>
        </div>
    {/if}

    {#if shownSplits.length}
        <div>
            <p class="font-medium">Stacks that {verb} split</p>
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
        target="_blank">{stack.title || stack.id}</A
    >
{/snippet}

<div class="space-y-4" data-slot="project-stacking-settings">
    <Large>Stacking Version</Large>
    {#if stackingQuery.isError}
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
                <span class="text-foreground font-medium">{current?.name ?? `Version ${stacking.version}`}</span
                >{#if current?.description}{`: ${current.description}`}{/if}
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
            <div>
                <Button onclick={review} variant="outline">Upgrade stacking</Button>
            </div>
        {/if}

        <Field.Field data-invalid={ruleErrors.length > 0 ? true : undefined} data-slot="stacking-rules">
            <Field.Label class="text-lg font-semibold" for="stacking-rules">Stacking Rules</Field.Label>
            <Textarea
                bind:ref={rulesInput}
                id="stacking-rules"
                class="overflow-x-auto font-mono"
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
            <Field.Description id="stacking-rules-description">
                One rule per line, written as matchers, then -&gt; and an action; lines starting with # are comments. Your rules come before the built-in rules,
                and the first rule that matches wins. Rules change how new events are grouped into stacks; existing stacks are not changed.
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
                automatically, except for rules you turn off or override.
            </Muted>
            <div class="flex flex-wrap items-center gap-x-3 gap-y-1 text-sm" data-slot="stacking-built-in-summary">
                <span>{builtInSummary}</span>
                {#if customizedSummary}
                    <span class="text-muted-foreground">{customizedSummary}</span>
                {/if}
                <Button aria-expanded={showBuiltIn} class="h-auto px-0" onclick={() => (showBuiltIn = !showBuiltIn)} variant="link"
                    >{showBuiltIn ? 'Hide built-in rules' : 'Show built-in rules'}</Button
                >
            </div>
            {#if changedRules.length}
                <ul class="space-y-2 rounded-md border p-3 text-sm" data-slot="stacking-changed-rules">
                    {#each changedRules as change (`${change.kind}:${change.savedId}`)}
                        <li class="flex flex-wrap items-center justify-between gap-2">
                            <span class="min-w-0 break-all">{describeChange(change)}</span>
                            <Button class="h-7 shrink-0 px-2 text-xs" onclick={() => keepChange(change)} size="sm" variant="outline"
                                >{!change.currentId ? 'Dismiss' : change.kind === 'off' ? 'Keep it off' : 'Keep my override'}</Button
                            >
                        </li>
                    {/each}
                </ul>
            {/if}
            {#if showBuiltIn}
                <StackingBuiltInRules
                    changed={changedIds}
                    {disabled}
                    hits={testIsStale ? undefined : testHits}
                    onoverride={overrideRule}
                    ontoggle={toggleRule}
                    {overridden}
                    platforms={stacking.platforms ?? []}
                    ruleSets={stacking.rule_sets}
                />
            {/if}
        </div>

        <div class="flex flex-wrap gap-2">
            <Button disabled={test.isPending} onclick={testRules} variant="outline">{test.isPending ? 'Testing...' : 'Test rules'}</Button>
            <Button disabled={!changed || update.isPending} onclick={saveRules}>Save rules</Button>
        </div>

        {#if testResult}
            <div aria-live="polite" class="space-y-3 rounded-md border p-3 text-sm" data-slot="stacking-test-results">
                <p class="font-medium">Test results</p>
                {#if testIsStale}
                    <Muted>Your rules changed since this test. Test again to see their effect.</Muted>
                {/if}
                {#if testResult.preview.events_sampled === 0}
                    <Muted>This project has no recent errors to test against.</Muted>
                {:else}
                    {@render previewSummary(testResult.preview, 'would')}
                    {#if testedLines.length}
                        <div>
                            <p class="font-medium">Your rules</p>
                            <ul class="space-y-1" data-slot="stacking-test-lines">
                                {#each testedLines as line (line.line)}
                                    <li class="flex items-start justify-between gap-3">
                                        <code class="min-w-0 font-mono text-xs break-all">{line.text}</code>
                                        <span class={line.hits > 0 ? 'shrink-0' : 'text-muted-foreground shrink-0'}
                                            >{line.hits > 0 ? `${line.hits.toLocaleString()} matched` : 'No matches'}</span
                                        >
                                    </li>
                                {/each}
                            </ul>
                        </div>
                    {/if}
                {/if}
            </div>
        {/if}
    {/if}
</div>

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

        <div class="space-y-3 text-sm" data-slot="stacking-preview">
            {#if stacking?.upgrade_rules}
                <div class="space-y-1" data-slot="stacking-upgrade-rules">
                    <p class="font-medium">Your User Namespaces and Common Methods settings become these stacking rules</p>
                    <pre class="bg-muted overflow-x-auto rounded-md p-2 font-mono text-xs">{stacking.upgrade_rules}</pre>
                </div>
            {/if}
            {#if previewQuery.isPending}
                <Muted>Loading preview...</Muted>
            {:else if previewQuery.isError}
                <Muted>Could not load the preview. You can still upgrade.</Muted>
            {:else if preview}
                {@render previewSummary(preview, 'would')}
            {/if}
        </div>

        <Dialog.Footer>
            <Button onclick={() => (open = false)} variant="outline">Cancel</Button>
            <Button disabled={update.isPending} onclick={confirm}>Upgrade</Button>
        </Dialog.Footer>
    </Dialog.Content>
</Dialog.Root>
