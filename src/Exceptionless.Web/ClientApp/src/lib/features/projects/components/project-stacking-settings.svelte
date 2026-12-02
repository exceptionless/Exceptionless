<script lang="ts">
    import type { ProblemDetails } from '@foundatiofx/fetchclient';

    import { resolve } from '$app/paths';
    import { toast } from 'svelte-sonner';

    import type { StackingPreviewStack } from '#features/projects/models.ts';

    import { A, Large, Muted } from '#comp/typography/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Dialog from '#comp/ui/dialog/index.ts';
    import * as Field from '#comp/ui/field/index.ts';
    import { Skeleton } from '#comp/ui/skeleton/index.ts';
    import { Textarea } from '#comp/ui/textarea/index.ts';
    import { getProjectStacking, getProjectStackingPreview, updateProjectStacking } from '#features/projects/api.svelte.ts';
    import { formatLongDate } from '#features/shared/dates.ts';

    interface Props {
        projectId: string;
    }

    const MAX_EXAMPLES = 5;
    const PLATFORM_AWARE_VERSION = 2;
    const RULES_DOCS_URL = 'https://exceptionless.com/docs/concepts/stacking/#stacking-rules';
    const RULES_PLACEHOLDER = [
        '# Frames: mark library code, or your own code',
        'path:**/legacy/** -app',
        'namespace:Acme.Plugins +app',
        '# Group matching errors into one stack',
        'type:System.TimeoutException message:"*upstream*" -> upstream-timeout',
        '# Remove variable parts from messages',
        'parameterize: order-[a-z0-9]+'
    ].join('\n');

    let { projectId }: Props = $props();

    let targetVersion = $state<number>();
    let open = $state(false);
    let rulesDraft = $state<string>();
    let ruleErrors = $state<string[]>([]);

    const route = {
        get id() {
            return projectId;
        }
    };
    const stackingQuery = getProjectStacking({
        route
    });
    const previewQuery = getProjectStackingPreview({
        route,
        version: () => (open ? targetVersion : undefined)
    });
    const update = updateProjectStacking({
        route
    });
    const savedRules = $derived(stackingQuery.data?.rules ?? '');
    const rules = $derived(rulesDraft ?? savedRules);
    const rulesChanged = $derived(rules !== savedRules);

    const stacking = $derived(stackingQuery.data);
    const current = $derived(stacking?.versions.find((v) => v.version === stacking.version));
    const target = $derived(stacking?.versions.find((v) => v.version === targetVersion));
    const canUpgrade = $derived(!!stacking && stacking.version < stacking.latest_version);
    // Upgrading to the latest version has its own button; every other version can be switched to.
    const otherVersions = $derived(stacking?.versions.filter((v) => v.version !== stacking.version && v.version !== stacking.latest_version) ?? []);
    const notificationsHeldUntil = $derived(
        stacking?.notifications_held_until_utc ? formatLongDate(new Date(stacking.notifications_held_until_utc)) : undefined
    );
    const preview = $derived(previewQuery.data);
    const merges = $derived((preview?.merges ?? []).slice(0, MAX_EXAMPLES));
    const splits = $derived((preview?.splits ?? []).slice(0, MAX_EXAMPLES));

    async function confirm() {
        if (targetVersion === undefined) {
            return;
        }

        try {
            await update.mutateAsync({
                version: targetVersion
            });
            toast.success(`Stacking changed to ${target?.name ?? `version ${targetVersion}`}.`);
            open = false;
        } catch {
            toast.error('Could not change the stacking version. Please try again.');
        }
    }

    function review(version: number | undefined) {
        if (version === undefined) {
            return;
        }

        targetVersion = version;
        open = true;
    }

    async function saveRules() {
        ruleErrors = [];

        try {
            await update.mutateAsync({
                rules
            });
            rulesDraft = undefined;
            toast.success(rules.trim() ? 'Stacking rules saved. They apply to new events.' : 'Stacking rules removed.');
        } catch (error) {
            const problem = error as ProblemDetails;
            const lineErrors = problem?.status === 422 ? (problem.errors?.['rules'] ?? []) : [];
            if (lineErrors.length > 0) {
                ruleErrors = lineErrors;
            } else {
                toast.error('Could not save the stacking rules. Please try again.');
            }
        }
    }
</script>

{#snippet stackLink(stack: StackingPreviewStack)}
    <A
        href={resolve('/(app)/stack/[stackId=objectid]', {
            stackId: stack.id
        })}
        target="_blank">{stack.title || stack.id}</A
    >
{/snippet}

<div class="space-y-2" data-slot="project-stacking-settings">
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
            <Large class="block pt-4">Stacking Rules</Large>
            <Skeleton class="h-36 w-full" />
        </div>
    {:else if stacking}
        <Muted>
            <span class="text-foreground font-medium">{current?.name ?? `Version ${stacking.version}`}</span
            >{#if current?.description}{`: ${current.description}`}{/if}
        </Muted>
        {#if canUpgrade}
            <Muted>
                Platform-aware stacking parses stack traces on the server and groups errors by where they happened in your code, so stacks survive new builds
                and deploys.
            </Muted>
        {/if}

        {#if notificationsHeldUntil}
            <Muted data-slot="stacking-notification-hold">
                {`Stacking changed recently, so errors you already had are starting new stacks. Until ${notificationsHeldUntil}, new stacks don't send new error notifications.`}
            </Muted>
        {/if}

        <div class="flex flex-wrap gap-2">
            {#if canUpgrade}
                <Button onclick={() => review(stacking.latest_version)} variant="outline">Upgrade stacking</Button>
            {/if}
            {#each otherVersions as other (other.version)}
                <Button onclick={() => review(other.version)} variant="outline">Switch to {other.name}</Button>
            {/each}
        </div>

        <Field.Field class="pt-4" data-invalid={ruleErrors.length > 0 ? true : undefined} data-slot="stacking-rules">
            <Field.Label class="text-lg font-semibold" for="stacking-rules">Stacking Rules</Field.Label>
            <Textarea
                id="stacking-rules"
                class="overflow-x-auto font-mono"
                wrap="off"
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
            <Field.Description>
                One rule per line; lines starting with # are comments. Rules change how new events are grouped into stacks; existing stacks are not changed.
                <A href={RULES_DOCS_URL} rel="noopener noreferrer" target="_blank">Learn about stacking rules</A>
            </Field.Description>
            <Field.Error
                errors={ruleErrors.map((message) => ({
                    message
                }))}
            />
            {#if stacking.version < PLATFORM_AWARE_VERSION}
                <Muted data-slot="stacking-rules-note">Rules only apply to Platform-aware stacking. Upgrade stacking for them to take effect.</Muted>
            {/if}
            <div>
                <Button disabled={!rulesChanged || update.isPending} onclick={saveRules}>Save rules</Button>
            </div>
        </Field.Field>
    {/if}
</div>

<Dialog.Root bind:open>
    <Dialog.Content class="max-h-[calc(100dvh-2rem)] overflow-y-auto sm:max-w-xl">
        <Dialog.Header>
            <Dialog.Title>Change to {target?.name ?? `version ${targetVersion}`} stacking</Dialog.Title>
            <Dialog.Description>
                This restacks your 1,000 most recent errors with the new version to show what would change. Nothing changes until you confirm. After the change,
                new errors go into new stacks; existing stacks keep their events and status. New stacks don't send new error notifications for a day. If you're
                also updating your Exceptionless clients, change the stacking version first.
            </Dialog.Description>
        </Dialog.Header>

        <div class="space-y-3 text-sm" data-slot="stacking-preview">
            {#if previewQuery.isPending}
                <Muted>Loading preview...</Muted>
            {:else if previewQuery.isError}
                <Muted>Could not load the preview. You can still change the version.</Muted>
            {:else if preview}
                <p>
                    Sampled {preview.events_sampled.toLocaleString()} events. Stacks: {preview.stacks_before.toLocaleString()} to
                    {preview.stacks_after.toLocaleString()}. {preview.merged_stacks.toLocaleString()} merged, {preview.split_stacks.toLocaleString()} split.
                </p>

                {#if merges.length}
                    <div>
                        <p class="font-medium">Stacks that would merge</p>
                        <ul class="list-disc space-y-1 pl-5" data-slot="stacking-merges">
                            {#each merges as group, index (index)}
                                <li>
                                    {#each group as stack, stackIndex (stack.id)}{#if stackIndex > 0}<span class="text-muted-foreground">&#32;and&#32;</span
                                            >{/if}{@render stackLink(stack)}{/each}
                                </li>
                            {/each}
                        </ul>
                    </div>
                {/if}

                {#if splits.length}
                    <div>
                        <p class="font-medium">Stacks that would split</p>
                        <ul class="list-disc space-y-1 pl-5" data-slot="stacking-splits">
                            {#each splits as split (split.stack.id)}
                                <li>{@render stackLink(split.stack)} into {split.new_stack_count}</li>
                            {/each}
                        </ul>
                    </div>
                {/if}
            {/if}
        </div>

        <Dialog.Footer>
            <Button onclick={() => (open = false)} variant="outline">Cancel</Button>
            <Button disabled={update.isPending} onclick={confirm}>Change stacking</Button>
        </Dialog.Footer>
    </Dialog.Content>
</Dialog.Root>
