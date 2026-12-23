<script lang="ts">
    import ChevronDown from '@lucide/svelte/icons/chevron-down';

    import type { StackingRuleInfo, StackingRuleSetInfo } from '#features/projects/models.ts';

    import { Muted } from '#comp/typography/index.ts';
    import { Badge } from '#comp/ui/badge/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Collapsible from '#comp/ui/collapsible/index.ts';
    import { Switch } from '#comp/ui/switch/index.ts';
    import { cn } from '#lib/utils.ts';

    interface Props {
        /** Current ids of the turned off or overridden rules that changed since the project saved them. */
        changed: ReadonlySet<string>;
        /** Current ids of the rule sets and rules that are turned off. */
        disabled: ReadonlySet<string>;
        /** How many tested errors each rule matched, after a test. */
        hits?: ReadonlyMap<string, number>;
        /** Copies the rule into the project's rules to edit. The built-in rule keeps applying. */
        onadd: (rule: StackingRuleInfo, ruleSet: StackingRuleSetInfo) => void;
        /** Copies the rule into the project's rules and turns the built-in rule off. */
        onreplace: (rule: StackingRuleInfo, ruleSet: StackingRuleSetInfo) => void;
        ontoggle: (id: string, enabled: boolean) => void;
        /** Current ids of the rules the project's own rules override. */
        overridden: ReadonlySet<string>;
        /** The platforms of the project's recent errors, most common first. Their rules are listed first. */
        platforms: readonly string[];
        ruleSets: StackingRuleSetInfo[];
    }

    let { changed, disabled, hits, onadd, onreplace, ontoggle, overridden, platforms, ruleSets }: Props = $props();

    let openPlatforms = $state<Record<string, boolean>>({});
    let openSets = $state<Record<string, boolean>>({});
    let showOthers = $state(false);

    // A platform's own rules are its base set, whose title names the platform.
    const groups = $derived.by(() => {
        const byPlatform: Record<string, StackingRuleSetInfo[]> = {};
        for (const ruleSet of ruleSets) {
            (byPlatform[ruleSet.platform] ??= []).push(ruleSet);
        }

        return Object.entries(byPlatform).map(([platform, sets]) => ({
            platform,
            sets,
            title: sets.find((set) => set.name === 'base')?.title ?? platform
        }));
    });

    // The platforms the project sends come first; the rest are tucked away until asked for.
    const used = $derived(platforms.flatMap((platform) => groups.filter((group) => group.platform === platform)));
    const others = $derived(used.length > 0 ? groups.filter((group) => !platforms.includes(group.platform)) : []);
    const shown = $derived(used.length > 0 ? used : groups);

    function countChanged(sets: StackingRuleSetInfo[]) {
        return sets.filter((set) => disabled.has(set.id) || set.rules.some((rule) => disabled.has(rule.id) || overridden.has(rule.id))).length;
    }

    function setHits(ruleSet: StackingRuleSetInfo) {
        return ruleSet.rules.reduce((total, rule) => total + (hits?.get(rule.id) ?? 0), 0);
    }
</script>

{#snippet hitCount(count: number)}
    {#if hits}
        <Badge class="shrink-0" variant={count > 0 ? 'info' : 'outline'}>{count > 0 ? `${count.toLocaleString()} matched` : 'No matches'}</Badge>
    {/if}
{/snippet}

{#snippet platformGroup(group: { platform: string; sets: StackingRuleSetInfo[]; title: string })}
    {@const off = countChanged(group.sets)}
    <Collapsible.Root bind:open={() => openPlatforms[group.platform] ?? false, (open) => (openPlatforms[group.platform] = open)} class="rounded-md border">
        <Collapsible.Trigger
            class="hover:bg-muted/50 focus-visible:ring-ring/50 flex w-full items-center gap-2 rounded-md px-3 py-2 text-left text-sm font-medium outline-none focus-visible:ring-3"
        >
            <ChevronDown aria-hidden="true" class={cn('size-4 shrink-0 transition-transform', openPlatforms[group.platform] && 'rotate-180')} />
            <span class="flex-1">{group.title}</span>
            <span class="text-muted-foreground font-normal">
                {group.sets.length === 1 ? '1 rule set' : `${group.sets.length} rule sets`}{off > 0 ? `, ${off} customized` : ''}
            </span>
        </Collapsible.Trigger>
        <Collapsible.Content>
            <ul class="space-y-2 px-3 pb-3">
                {#each group.sets as ruleSet (ruleSet.id)}
                    {@render ruleSetItem(ruleSet)}
                {/each}
            </ul>
        </Collapsible.Content>
    </Collapsible.Root>
{/snippet}

{#snippet ruleSetItem(ruleSet: StackingRuleSetInfo)}
    {@const setEnabled = !disabled.has(ruleSet.id)}
    <li class="rounded-md border p-3" data-slot="stacking-rule-set">
        <div class="flex items-start gap-3">
            <Switch
                aria-label={`Use the ${ruleSet.title} rules`}
                checked={setEnabled}
                class="mt-0.5"
                onCheckedChange={(checked) => ontoggle(ruleSet.id, checked)}
            />
            <div class="min-w-0 flex-1 space-y-1">
                <div class="flex flex-wrap items-center gap-2">
                    <span class="text-sm font-medium">{ruleSet.title}</span>
                    {#if changed.has(ruleSet.id)}
                        <Badge variant="outline">Changed</Badge>
                    {/if}
                    {@render hitCount(setHits(ruleSet))}
                </div>
                {#if ruleSet.description}
                    <Muted class="text-xs">{ruleSet.description}</Muted>
                {/if}
                <Collapsible.Root bind:open={() => openSets[ruleSet.id] ?? false, (open) => (openSets[ruleSet.id] = open)}>
                    <Collapsible.Trigger
                        class="text-muted-foreground hover:text-foreground focus-visible:ring-ring/50 flex items-center gap-1 rounded-md text-xs outline-none focus-visible:ring-3"
                    >
                        <ChevronDown aria-hidden="true" class={cn('size-3 transition-transform', openSets[ruleSet.id] && 'rotate-180')} />
                        {ruleSet.rules.length === 1 ? '1 rule' : `${ruleSet.rules.length} rules`}
                    </Collapsible.Trigger>
                    <Collapsible.Content>
                        <ul class="mt-2 space-y-2">
                            {#each ruleSet.rules as rule (rule.id)}
                                {@const isOverridden = overridden.has(rule.id)}
                                <li class="flex flex-wrap items-start gap-2">
                                    <Switch
                                        aria-label={`Use rule: ${rule.text}`}
                                        checked={setEnabled && !isOverridden && !disabled.has(rule.id)}
                                        class="mt-0.5"
                                        disabled={!setEnabled || isOverridden}
                                        onCheckedChange={(checked) => ontoggle(rule.id, checked)}
                                        size="sm"
                                    />
                                    <div class="min-w-48 flex-1">
                                        <code class="block font-mono text-xs break-all whitespace-pre-wrap">{rule.text}</code>
                                        {#if rule.comment}
                                            <Muted class="text-xs">{rule.comment}</Muted>
                                        {/if}
                                    </div>
                                    {#if changed.has(rule.id)}
                                        <Badge class="shrink-0" variant="outline">Changed</Badge>
                                    {/if}
                                    {@render hitCount(hits?.get(rule.id) ?? 0)}
                                    {#if isOverridden}
                                        <Badge class="shrink-0" variant="secondary">Replaced</Badge>
                                    {:else}
                                        <div class="ml-auto flex shrink-0 items-center gap-1">
                                            <Button
                                                aria-label={`Add a rule like this: ${rule.text}`}
                                                class="h-6 px-2 text-xs"
                                                onclick={() => onadd(rule, ruleSet)}
                                                size="sm"
                                                variant="ghost"
                                            >
                                                Add a rule like this
                                            </Button>
                                            <Button
                                                aria-label={`Replace rule: ${rule.text}`}
                                                class="text-muted-foreground h-6 px-2 text-xs"
                                                onclick={() => onreplace(rule, ruleSet)}
                                                size="sm"
                                                variant="ghost"
                                            >
                                                Replace
                                            </Button>
                                        </div>
                                    {/if}
                                </li>
                            {/each}
                        </ul>
                    </Collapsible.Content>
                </Collapsible.Root>
            </div>
        </div>
    </li>
{/snippet}

<div class="space-y-2" data-slot="stacking-built-in-rules">
    {#each shown as group (group.platform)}
        {@render platformGroup(group)}
    {/each}

    {#if others.length > 0}
        <Collapsible.Root bind:open={showOthers}>
            <Collapsible.Trigger
                class="text-muted-foreground hover:text-foreground focus-visible:ring-ring/50 flex items-center gap-1 rounded-md text-sm outline-none focus-visible:ring-3"
            >
                <ChevronDown aria-hidden="true" class={cn('size-4 transition-transform', showOthers && 'rotate-180')} />
                {others.length === 1 ? '1 other platform' : `${others.length} other platforms`}
            </Collapsible.Trigger>
            <Collapsible.Content class="mt-2 space-y-2">
                {#each others as group (group.platform)}
                    {@render platformGroup(group)}
                {/each}
            </Collapsible.Content>
        </Collapsible.Root>
    {/if}
</div>
