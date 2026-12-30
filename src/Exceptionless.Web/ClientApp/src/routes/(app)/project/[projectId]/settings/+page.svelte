<script lang="ts">
    import { resolve } from '$app/paths';
    import { page } from '$app/state';
    import { toast } from 'svelte-sonner';
    import { debounce } from 'throttle-debounce';

    import type { UpdateProject } from '#features/projects/models.ts';

    import { A, H4, Large, Muted } from '#comp/typography/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import { Input } from '#comp/ui/input/index.ts';
    import { Label } from '#comp/ui/label/index.ts';
    import { Switch } from '#comp/ui/switch/index.ts';
    import {
        deleteProjectConfig,
        deleteProjectData,
        getProjectConfig,
        getProjectQuery,
        getProjectStackingQuery,
        postProjectConfig,
        postProjectData,
        updateProject
    } from '#features/projects/api.svelte.ts';
    import ProjectLogLevel from '#features/projects/components/project-log-level.svelte';
    import ProjectStackingSettings from '#features/projects/components/project-stacking-settings.svelte';

    let toastId = $state<number | string>();
    const projectId = $derived(page.params.projectId || '');
    const projectQuery = getProjectQuery({
        route: {
            get id() {
                return projectId;
            }
        }
    });

    const update = updateProject({
        route: {
            get id() {
                return projectId;
            }
        }
    });

    // Platform-aware stacking (version 2) uses stacking rules instead of Common Methods, and reads User Namespaces after the built-in rules.
    const stackingQuery = getProjectStackingQuery({
        route: {
            get id() {
                return projectId;
            }
        }
    });
    const usesLegacyStacking = $derived(stackingQuery.data !== undefined && stackingQuery.data.version < 2);

    const projectConfigQuery = getProjectConfig({
        route: {
            get id() {
                return projectId;
            }
        }
    });

    const updateProjectConfig = postProjectConfig({
        route: {
            get id() {
                return projectId;
            }
        }
    });

    const removeProjectConfig = deleteProjectConfig({
        route: {
            get id() {
                return projectId;
            }
        }
    });

    const updateProjectData = postProjectData({
        route: {
            get id() {
                return projectId;
            }
        }
    });

    const removeProjectData = deleteProjectData({
        route: {
            get id() {
                return projectId;
            }
        }
    });

    let dataExclusions = $state('');
    let excludePrivateInformation = $state(false);
    let userNamespaces = $state('');
    let commonMethods = $state('');
    let userAgents = $state('');
    let deleteBotDataEnabled = $state(false);
    const settings = $derived(projectConfigQuery.data?.settings ?? {});
    // Stacking reads these from the project's data, not its client configuration.
    const projectData = $derived((projectQuery.data?.data ?? {}) as Record<string, unknown>);
    const savedUserNamespaces = $derived(typeof projectData.UserNamespaces === 'string' ? projectData.UserNamespaces : '');
    const savedCommonMethods = $derived(typeof projectData.CommonMethods === 'string' ? projectData.CommonMethods : '');

    const dataExclusionsIsDirty = $derived(dataExclusions !== settings['@@DataExclusions']);
    const excludePrivateInformationIsDirty = $derived(excludePrivateInformation !== (settings['@@IncludePrivateInformation'] === 'false'));
    const userNamespacesIsDirty = $derived(userNamespaces !== savedUserNamespaces);
    const commonMethodsIsDirty = $derived(commonMethods !== savedCommonMethods);
    const userAgentsIsDirty = $derived(userAgents !== (settings['@@UserAgentBotPatterns'] as string));
    const deleteBotDataEnabledIsDirty = $derived(deleteBotDataEnabled !== projectQuery.data?.delete_bot_data_enabled);

    async function saveCommonMethods() {
        if (!commonMethodsIsDirty) {
            return;
        }

        await updateOrRemoveProjectData('CommonMethods', commonMethods, 'Common Methods');
    }

    async function saveDataExclusion() {
        if (!dataExclusionsIsDirty) {
            return;
        }

        await updateOrRemoveProjectConfig('@@DataExclusions', dataExclusions, 'Data Exclusions');
    }

    async function saveDeleteBotDataEnabled() {
        if (!deleteBotDataEnabledIsDirty) {
            return;
        }

        toast.dismiss(toastId);

        try {
            const data: Partial<UpdateProject> = {
                delete_bot_data_enabled: deleteBotDataEnabled
            };
            await update.mutateAsync(data as UpdateProject);

            toastId = toast.success(`Successfully updated Delete Bot Data Enabled setting.`);
        } catch {
            toast.dismiss(toastId);
            toastId = toast.error(`Error updating Delete Bot Data Enabled setting. Please try again.`);
        }
    }

    async function saveIncludePrivateInformation() {
        if (!excludePrivateInformationIsDirty) {
            return;
        }

        await updateOrRemoveProjectConfig('@@IncludePrivateInformation', excludePrivateInformation ? 'false' : null, 'Exclude Private Information');
    }

    async function saveUserAgents() {
        if (!userAgentsIsDirty) {
            return;
        }

        await updateOrRemoveProjectConfig('@@UserAgentBotPatterns', userAgents, 'User Agents');
    }

    async function saveUserNamespaces() {
        if (!userNamespacesIsDirty) {
            return;
        }

        await updateOrRemoveProjectData('UserNamespaces', userNamespaces, 'User Namespaces');
    }

    async function updateOrRemoveProjectConfig(key: string, value: null | string, displayName: string) {
        toast.dismiss(toastId);

        try {
            if (value) {
                await updateProjectConfig.mutateAsync({
                    key,
                    value
                });
            } else {
                await removeProjectConfig.mutateAsync({
                    key
                });
            }

            toastId = toast.success(`Successfully updated ${displayName} setting.`);
        } catch {
            toastId = toast.error(`Error updating ${displayName}'s setting. Please try again.`);
        }
    }

    async function updateOrRemoveProjectData(key: string, value: string, displayName: string) {
        toast.dismiss(toastId);

        try {
            if (value.trim()) {
                await updateProjectData.mutateAsync({
                    key,
                    value
                });
            } else {
                await removeProjectData.mutateAsync({
                    key
                });
            }

            toastId = toast.success(`Successfully updated ${displayName} setting.`);
        } catch {
            toastId = toast.error(`Error updating ${displayName}'s setting. Please try again.`);
        }
    }

    const debouncedSaveDataExclusion = debounce(500, saveDataExclusion);
    const debouncedSaveIncludePrivateInformation = debounce(500, saveIncludePrivateInformation);
    const debouncedSaveUserNamespaces = debounce(500, saveUserNamespaces);
    const debouncedSaveCommonMethods = debounce(500, saveCommonMethods);
    const debouncedSaveUserAgents = debounce(500, saveUserAgents);
    const debouncedSaveDeleteBotDataEnabled = debounce(500, saveDeleteBotDataEnabled);

    $effect(() => {
        if (projectConfigQuery.dataUpdatedAt) {
            dataExclusions = settings['@@DataExclusions'] ?? '';
            excludePrivateInformation = settings['@@IncludePrivateInformation'] === 'false';
            userAgents = settings['@@UserAgentBotPatterns'] ?? '';
        }

        if (projectQuery.dataUpdatedAt) {
            deleteBotDataEnabled = projectQuery.data?.delete_bot_data_enabled ?? false;
            userNamespaces = savedUserNamespaces;
            commonMethods = savedCommonMethods;
        }
    });
</script>

<div class="space-y-6">
    <section class="space-y-2">
        <H4>Default Log Level</H4>
        <Muted>
            The default log level controls the minimum log level that should be accepted for log events. Log levels can also be overridden at the log stack
            level.
        </Muted>

        <ProjectLogLevel source="*" {projectId} />
    </section>

    <section class="space-y-2">
        <H4>Data Exclusions</H4>
        <Muted>
            A comma delimited list of field names that should be removed from any error report data (e.g., extended data properties, form fields, cookies and
            query parameters). You can also specify a <A href="https://exceptionless.com/docs/security/" target="_blank">field name with wildcards (*)</A> to specify
            starts with, ends with, or contains just to be extra safe.
        </Muted>
        <Input type="text" placeholder="Example: *Password*, CreditCard*, SSN" bind:value={dataExclusions} onchange={debouncedSaveDataExclusion} />

        <div class="flex items-center space-x-2 pt-1">
            <Switch id="exclude-private-info" bind:checked={excludePrivateInformation} onCheckedChange={debouncedSaveIncludePrivateInformation} />
            <Label for="exclude-private-info">
                Automatically remove user identifiable information from events (e.g., Machine Name, User Information, IP Addresses and more...).
            </Label>
        </div>
    </section>

    <section class="space-y-2" id="error-stacking">
        <H4>Error Stacking</H4>
        <div class="space-y-4">
            <!-- Unsaved rules belong to one project, so switching projects starts over. -->
            {#key projectId}
                <ProjectStackingSettings {projectId} />
            {/key}

            {#if stackingQuery.data || stackingQuery.isError}
                <div class="space-y-2">
                    <Large>User Namespaces</Large>
                    {#if usesLegacyStacking}
                        <Muted>
                            A comma delimited list of the namespace names that your applications code belongs to. If this value is set, only methods inside of
                            these namespaces will be considered as stacking targets.
                        </Muted>
                    {:else}
                        <Muted>
                            A comma delimited list of the namespaces your application's code is in, such as Contoso. When set, frames whose namespace starts
                            with one of these are your code and frames in any other namespace are library code. Built-in rules and your stacking rules still
                            apply first.
                        </Muted>
                    {/if}
                    <Input type="text" placeholder="Example: Contoso" bind:value={userNamespaces} onchange={debouncedSaveUserNamespaces} />
                </div>
            {/if}

            {#if usesLegacyStacking}
                <div class="space-y-2">
                    <Large>Common Methods</Large>
                    <Muted>
                        A comma delimited list of common method names that should not be used as stacking targets. This is useful when your code contains shared
                        utility methods that throw a lot of errors.
                    </Muted>
                    <Input type="text" placeholder="Example: Assert, Writeline" bind:value={commonMethods} onchange={debouncedSaveCommonMethods} />
                    <Muted>Upgrading to Platform-aware stacking turns Common Methods into stacking rules. User Namespaces keeps applying.</Muted>
                </div>
            {/if}

            <div class="space-y-2">
                <Large>JavaScript Source Maps</Large>
                <Muted>
                    Exceptionless automatically discovers public source maps. Upload and manage maps when they are private or are not published with your
                    generated JavaScript.
                </Muted>
                <Button
                    href={resolve('/(app)/project/[projectId]/source-maps', {
                        projectId
                    })}
                    variant="outline"
                >
                    Manage source maps
                </Button>
            </div>
        </div>
    </section>

    <section class="space-y-2">
        <H4>Spam Detection</H4>
        <Muted>A comma delimited list of user agents that should be ignored</Muted>
        <Input type="text" placeholder="Example: SpamBot" bind:value={userAgents} onchange={debouncedSaveUserAgents} />

        <div class="flex items-center space-x-2 pt-1">
            <Switch id="delete-bot-data" bind:checked={deleteBotDataEnabled} onCheckedChange={debouncedSaveDeleteBotDataEnabled} />
            <Label for="delete-bot-data">Reduce noise by automatically hiding high volumes of events coming from a single client IP address.</Label>
        </div>
    </section>
</div>
