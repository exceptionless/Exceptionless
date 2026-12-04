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
    const disabled = $derived(new Set(disabledList));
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

    // Editing a built-in rule turns it off and copies it into the project's rules, where it can be changed.
    function editRule(rule: StackingRuleInfo, ruleSet: StackingRuleSetInfo) {
        const existing = rules.trimEnd();
        rulesDraft = `${existing ? `${existing}\n` : ''}# Edited from the built-in ${ruleSet.title} rules\n${rule.text}`;
        ruleErrors = [];
        toggleRule(rule.id, false);
        rulesInput?.focus();
        toast.success('Rule copied to your stacking rules and the built-in rule turned off.');
    }

    function getLineErrors(error: unknown) {
        const problem = error as ProblemDetails;
        return problem?.status === 422 ? [...(problem.errors?.['rules'] ?? []), ...(problem.errors?.['disabled_rules'] ?? [])] : [];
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
        const others = disabledList.filter((disabledId) => disabledId !== id);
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

        <div class="space-y-2">
            <Large class="block">Built-in Rules</Large>
            <Muted>
                Rules for each platform and framework, applied after yours. Turn off a rule set or a single rule, or edit a rule to copy it into your rules and
                change it there.
            </Muted>
            <StackingBuiltInRules {disabled} hits={testIsStale ? undefined : testHits} onedit={editRule} ontoggle={toggleRule} ruleSets={stacking.rule_sets} />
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
