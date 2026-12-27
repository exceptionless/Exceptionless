<script lang="ts">
    import { goto } from '$app/navigation';
    import { resolve } from '$app/paths';
    import { page } from '$app/state';
    import { toast } from 'svelte-sonner';

    import ErrorMessage from '#comp/error-message.svelte';
    import { A, H3 } from '#comp/typography/index.ts';
    import { getOrganizationQuery } from '#features/organizations/api.svelte.ts';
    import OrganizationAdminActionsDropdownMenu from '#features/organizations/components/organization-admin-actions-dropdown-menu.svelte';
    import { organization } from '#features/organizations/context.svelte.ts';
    import { getProjectQuery } from '#features/projects/api.svelte.ts';
    import { isMissingOrDenied } from '#features/shared/query-problems.ts';
    import GlobalUser from '#features/users/components/global-user.svelte';

    import { routes } from './routes.svelte';

    let { children } = $props();

    const projectId = $derived(page.params.projectId || '');
    const projectQuery = getProjectQuery({
        route: {
            get id() {
                return projectId;
            }
        }
    });

    const organizationQuery = getOrganizationQuery({
        route: {
            get id() {
                return organization.current;
            }
        }
    });
    const currentPath = $derived(page.url.pathname);
    const configurePath = $derived(
        resolve('/(app)/project/[projectId]/configure', {
            projectId
        })
    );
    const settingsPath = $derived(
        resolve('/(app)/project/[projectId]/settings', {
            projectId
        })
    );
    const sourceMapsPath = $derived(
        resolve('/(app)/project/[projectId]/source-maps', {
            projectId
        })
    );
    const isConfigurePage = $derived(currentPath === configurePath || currentPath.startsWith(configurePath + '/'));
    const navigationRoutes = $derived(routes().filter((route) => route.href !== sourceMapsPath));

    function isNavigationRouteActive(routeHref: string): boolean {
        if (currentPath === routeHref || currentPath.startsWith(routeHref + '/')) {
            return true;
        }

        return routeHref === settingsPath && (currentPath === sourceMapsPath || currentPath.startsWith(sourceMapsPath + '/'));
    }

    $effect(() => {
        // After any other failure, such as a failed background refresh, stay on the page.
        if (isMissingOrDenied(projectQuery.error)) {
            toast.error(`The project "${projectId}" could not be found.`);
            goto(resolve('/(app)/project/list'));
            return;
        }

        if (projectQuery.data) {
            organization.current = projectQuery.data.organization_id;
        }
    });
</script>

<div>
    <div class="flex flex-wrap items-start justify-between gap-4">
        <div class="flex flex-col gap-1">
            <H3 class="flex flex-wrap items-center gap-x-1">
                {#if isConfigurePage}
                    <span>Send events</span>
                    {#if projectQuery.data}
                        <span>to {projectQuery.data.name}</span>
                    {/if}
                {:else}
                    {#if projectQuery.data}
                        <span>{projectQuery.data.name}</span>
                    {/if}
                    <span class="shrink-0">Settings</span>
                {/if}
            </H3>
        </div>
        <div class="flex items-center gap-2">
            {#if organizationQuery.data}
                <GlobalUser>
                    <OrganizationAdminActionsDropdownMenu organization={organizationQuery.data} />
                </GlobalUser>
            {/if}
        </div>
    </div>
    <div class="mt-6 space-y-6">
        {#if !isConfigurePage}
            <nav class="bg-muted flex w-full flex-row flex-nowrap gap-1 overflow-x-auto rounded-lg p-1">
                {#each navigationRoutes as route (route.href)}
                    {@const isActive = isNavigationRouteActive(String(route.href))}
                    <A
                        variant="ghost"
                        href={route.href}
                        data-sveltekit-reset={false}
                        class="shrink-0 rounded-md px-3 py-1.5 text-sm font-medium transition-colors {isActive
                            ? 'bg-background text-foreground shadow-xs'
                            : 'text-muted-foreground hover:bg-muted hover:text-foreground'}"
                    >
                        {route.title}
                    </A>
                {/each}
            </nav>
        {/if}
        {#if projectQuery.isLoadingError}
            <ErrorMessage message="Unable to load project data." />
        {:else}
            {@render children()}
        {/if}
    </div>
</div>
