<script lang="ts">
    import type { Snippet } from 'svelte';

    import { PUBLIC_INTERCOM_APPID } from '$app/env/public';
    import { beforeNavigate, goto } from '$app/navigation';
    import { resolve } from '$app/paths';
    import { page } from '$app/state';
    import { useMiddleware } from '@foundatiofx/fetchclient';
    import { useQueryClient } from '@tanstack/svelte-query';
    import { useInterval } from 'runed';
    import { tick } from 'svelte';
    import { SvelteURLSearchParams } from 'svelte/reactivity';
    import { fade } from 'svelte/transition';

    import type { AssistantContext } from '#features/assistant/assistant-starters.ts';
    import type { AssistantPromptRequest } from '#features/assistant/models.ts';
    import type { SavedView } from '#features/saved-views/models.ts';

    import { useSidebar } from '#comp/ui/sidebar/index.ts';
    import { resolveAssistantAccessState } from '#features/assistant/access-state.ts';
    import {
        getAssistantAccessQuery,
        getAssistantConversationSharingQuery,
        invalidateAssistantAccessQueries,
        putAssistantConversationSharingMutation
    } from '#features/assistant/api.svelte.ts';
    import { setAssistantControls } from '#features/assistant/controls.svelte.ts';
    import { assistantPageContext, type AssistantResourceContext } from '#features/assistant/page-context.svelte.ts';
    import { getIntercomTokenQuery } from '#features/auth/api.svelte.ts';
    import { accessToken, gotoLogin } from '#features/auth/index.svelte.ts';
    import { ChangePlanDialogHost, UpgradeRequiredDialog } from '#features/billing/index.ts';
    import {
        createOrganizationEventNotificationRefresher,
        invalidatePersistentEventQueries,
        type OrganizationEventNotificationRefresher
    } from '#features/events/api.svelte.ts';
    import { filterUsesPremiumFeatures, getSearchResourceForPathname } from '#features/events/premium-filter.ts';
    import { shouldLoadIntercomOrganization } from '#features/intercom/config.ts';
    import { buildIntercomBootOptions, IntercomShell } from '#features/intercom/index.ts';
    import { getIntercomRouteKey } from '#features/intercom/updates.ts';
    import { isShallowNavigationWithinPage } from '#features/navigation/shallow-navigation.ts';
    import { getVisibleUrl } from '#features/navigation/visible-url.ts';
    import Notifications from '#features/notifications/components/notifications.svelte';
    import SetupTopBar from '#features/onboarding/components/setup-top-bar.svelte';
    import { useFirstEventToast } from '#features/onboarding/first-event-toast.svelte.ts';
    import { useOrganizationOnboarding } from '#features/onboarding/onboarding-state.svelte.ts';
    import {
        getOrganizationQuery,
        getOrganizationsQuery,
        invalidateOrganizationQueries,
        invalidateOrganizationUsageQueries,
        invalidatePlanOverageQueries,
        invalidateUserMembershipQueries
    } from '#features/organizations/api.svelte.ts';
    import OrganizationNotifications from '#features/organizations/components/organization-notifications.svelte';
    import { organization, showOrganizationNotifications } from '#features/organizations/context.svelte.ts';
    import { premiumPage } from '#features/organizations/premium-page.svelte.ts';
    import { getUtcMonthKey, ORGANIZATION_USAGE_ROLLOVER_CHECK_INTERVAL_MS } from '#features/organizations/utils.ts';
    import ProductTourHost from '#features/product-tours/components/product-tour-host.svelte';
    import { setProductTourControls } from '#features/product-tours/controls.svelte.ts';
    import { isProductTourSetupRoute } from '#features/product-tours/eligibility.ts';
    import { productTourCheckpoint } from '#features/product-tours/state.svelte.ts';
    import { getOrganizationProjectsQuery, invalidateProjectQueries } from '#features/projects/api.svelte.ts';
    import { getSavedViewsQuery, invalidateSavedViewQueries, isSavedViewDeleted, putUserSavedViewOrder } from '#features/saved-views/api.svelte.ts';
    import { getPersonalSavedViewOrder, resolvePersonalSavedViewOrder } from '#features/saved-views/ordering.ts';
    import { savedViewHref } from '#features/saved-views/slugs.ts';
    import { appKeyboardShortcuts, isKeyboardShortcut } from '#features/shared/keyboard-shortcuts.ts';
    import { createProjectStackNotificationRefresher, invalidateStackQueries, type ProjectStackNotificationRefresher } from '#features/stacks/api.svelte.ts';
    import TaskPanel from '#features/tasks/components/task-panel.svelte';
    import { invalidateTokenQueries } from '#features/tokens/api.svelte.ts';
    import { getMeQuery, invalidateUserQueries } from '#features/users/api.svelte.ts';
    import { getGravatarFromCurrentUser } from '#features/users/gravatar.svelte.ts';
    import { invalidateWebhookQueries } from '#features/webhooks/api.svelte.ts';
    import { ChangeType, isEntityChangedType, isPlanOverageType, isUserMembershipChangedType, type WebSocketMessageType } from '#features/websockets/models.ts';
    import { isLimitedToHttp1, SseClient } from '#features/websockets/sse-client.svelte.ts';
    import { WebSocketClient } from '#features/websockets/web-socket-client.svelte.ts';
    import { Telemetry } from '#lib/telemetry/index.ts';
    import { getApiUrl } from '#shared/api/urls.ts';

    import { type NavigationItemContext, routes } from '../routes.svelte';
    import KeyboardShortcutsDialog from './(components)/keyboard-shortcuts-dialog.svelte';
    import Footer from './(components)/layouts/footer.svelte';
    import Navbar from './(components)/layouts/navbar.svelte';
    import SidebarOrganizationSwitcher from './(components)/layouts/sidebar-organization-switcher.svelte';
    import SidebarUser from './(components)/layouts/sidebar-user.svelte';
    import Sidebar from './(components)/layouts/sidebar.svelte';
    import NavigationCommand from './(components)/navigation-command.svelte';

    interface Props {
        children: Snippet;
    }

    let { children }: Props = $props();
    const assistantPageHref = resolve('/(app)/exie');
    let isAuthenticated = $derived(!!accessToken.current);
    let requiresPremium = $derived(
        premiumPage.requiresPremium || filterUsesPremiumFeatures(getVisibleUrl().searchParams.get('filter'), getSearchResourceForPathname(page.url.pathname))
    );
    const sidebar = useSidebar();
    let isCommandOpen = $state(false);
    let isAssistantOpen = $state(false);
    let AssistantPanel = $state<typeof import('#features/assistant/components/assistant-panel.svelte').default>();
    let assistantPromptRequest = $state<AssistantPromptRequest>();
    let isAssistantPage = $derived(page.url.pathname === assistantPageHref);
    let assistantResourceContext = $derived(isAssistantPage ? undefined : assistantPageContext.getContext(page.params.eventId, page.params.stackId));
    let assistantProjectId = $derived(
        isAssistantPage ? (getVisibleUrl().searchParams.get('project') ?? undefined) : (assistantResourceContext?.projectId ?? page.params.projectId)
    );
    let assistantPath = $derived(getAssistantPath(assistantResourceContext, getAssistantSourcePath()));
    let assistantExpandHref = $derived(buildAssistantPageHref(getVisibleHref(), assistantPath, assistantProjectId));
    let assistantReturnHref = $derived(getAssistantReturnHref());
    // The full-page view keeps the context of the page Exie was expanded from.
    let assistantContextBeforePage = $state<AssistantContext>();
    // Only the expand flow carries a source page; opening Exie directly has no page context.
    let isExpandedAssistantPage = $derived(isAssistantPage && (getVisibleUrl().searchParams.has('from') || getVisibleUrl().searchParams.has('context')));
    let assistantContext = $derived(
        isAssistantPage
            ? ((isExpandedAssistantPage ? assistantContextBeforePage : undefined) ?? getAssistantContextFromPath(assistantPath))
            : getAssistantContext(assistantResourceContext, page.params.projectId)
    );
    let commandResetKey = $state(0);
    let isKeyboardShortcutsOpen = $state(false);
    let isOrganizationSwitcherOpen = $state(false);
    let isImpersonateOrganizationOpen = $state(false);
    let isUserMenuOpen = $state(false);
    let productToursComponent = $state<ProductTourHost>();
    let sidebarElement = $state<HTMLDivElement | null>(null);

    setProductTourControls({
        getNavigationTarget: () => sidebarElement ?? undefined,
        openCatalog: () => openGuidedTours()
    });

    // Auto-reset premium page state on navigation so pages don't need cleanup. Shallow history
    // changes keep the page mounted, so it would not set the state again.
    beforeNavigate((navigation) => {
        if (isShallowNavigationWithinPage(navigation)) {
            return;
        }

        premiumPage.current = undefined;
    });

    async function askAssistant(prompt: string): Promise<void> {
        await loadAssistantPanel();
        isAssistantOpen = true;
        assistantPromptRequest = {
            id: crypto.randomUUID(),
            prompt
        };
    }

    function buildAssistantPageHref(returnHref: string, contextPath: string, projectId: string | undefined): string {
        const queryParameters = new SvelteURLSearchParams();
        queryParameters.set('from', returnHref);
        if (contextPath !== returnHref) {
            queryParameters.set('context', contextPath);
        }

        if (projectId) {
            queryParameters.set('project', projectId);
        }

        return `${assistantPageHref}?${queryParameters}`;
    }

    function closeProductTourOverlays(): void {
        isAssistantOpen = false;
        isCommandOpen = false;
        isImpersonateOrganizationOpen = false;
        isKeyboardShortcutsOpen = false;
        isOrganizationSwitcherOpen = false;
        isUserMenuOpen = false;
    }

    function getAssistantContext(context: AssistantResourceContext | undefined, routeProjectId: string | undefined): AssistantContext | undefined {
        if (context?.eventId) {
            return {
                kind: 'event',
                title: context.title
            };
        }

        if (context?.stackId) {
            return {
                kind: 'stack',
                title: context.title
            };
        }

        return routeProjectId
            ? {
                  kind: 'project'
              }
            : undefined;
    }

    function getAssistantContextFromPath(path: string): AssistantContext | undefined {
        const pathname = path.split(/[?#]/)[0] ?? '';
        if (/\/event\/[a-f0-9]{24}$/i.test(pathname)) {
            return {
                kind: 'event'
            };
        }

        if (/\/stack\/[a-f0-9]{24}$/i.test(pathname)) {
            return {
                kind: 'stack'
            };
        }

        return /\/project\/[a-f0-9]{24}\//i.test(pathname)
            ? {
                  kind: 'project'
              }
            : undefined;
    }

    function getAssistantPath(context: AssistantResourceContext | undefined, fallback: string): string {
        if (context?.eventId && context.stackId) {
            return resolve('/(app)/stack/[stackId=objectid]/event/[eventId=objectid]', {
                eventId: encodeURIComponent(context.eventId),
                stackId: encodeURIComponent(context.stackId)
            });
        }

        if (context?.eventId) {
            return resolve('/(app)/event/[eventId=objectid]', {
                eventId: encodeURIComponent(context.eventId)
            });
        }

        if (context?.stackId) {
            return resolve('/(app)/stack/[stackId=objectid]', {
                stackId: encodeURIComponent(context.stackId)
            });
        }

        return fallback;
    }

    function getAssistantReturnHref(): string {
        return normalizeAssistantHref(getVisibleUrl().searchParams.get('from')) ?? resolve('/(app)');
    }

    function getAssistantSourcePath(): string {
        if (!isAssistantPage) {
            return getVisibleHref();
        }

        const searchParams = getVisibleUrl().searchParams;
        return normalizeAssistantHref(searchParams.get('context')) ?? normalizeAssistantHref(searchParams.get('from')) ?? assistantPageHref;
    }

    function getVisibleHref(): string {
        const url = getVisibleUrl();
        return `${url.pathname}${url.search}`;
    }

    async function loadAssistantPanel(): Promise<void> {
        AssistantPanel ??= (await import('#features/assistant/components/assistant-panel.svelte')).default;
    }

    function normalizeAssistantHref(value: null | string): string | undefined {
        if (!value?.startsWith('/')) {
            return undefined;
        }

        const url = new URL(value, page.url.origin);
        if (url.origin !== page.url.origin || url.pathname === assistantPageHref || !url.pathname.startsWith(resolve(''))) {
            return undefined;
        }

        return `${url.pathname}${url.search}${url.hash}`;
    }

    async function openAssistantPanel(): Promise<void> {
        await loadAssistantPanel();
        isAssistantOpen = true;
    }

    function openCommandPalette(): void {
        commandResetKey += 1;
        isCommandOpen = true;
    }

    function openGuidedTours(): void {
        void productToursComponent?.openCatalog();
    }

    async function openImpersonateOrganization(): Promise<void> {
        isCommandOpen = false;
        isKeyboardShortcutsOpen = false;
        isOrganizationSwitcherOpen = false;
        isUserMenuOpen = false;
        await tick();
        isImpersonateOrganizationOpen = true;
    }

    async function openKeyboardShortcuts(): Promise<void> {
        isCommandOpen = false;
        isImpersonateOrganizationOpen = false;
        isOrganizationSwitcherOpen = false;
        isUserMenuOpen = false;
        await tick();
        isKeyboardShortcutsOpen = true;
    }

    async function openOrganizationSwitcher(): Promise<void> {
        isCommandOpen = false;
        isImpersonateOrganizationOpen = false;
        isKeyboardShortcutsOpen = false;
        isUserMenuOpen = false;
        if (singleOrganization?.id) {
            await goto(
                resolve('/(app)/organization/[organizationId]/manage', {
                    organizationId: singleOrganization.id
                })
            );
            return;
        }

        await tick();
        isOrganizationSwitcherOpen = true;
    }

    async function openUserMenu(): Promise<void> {
        isCommandOpen = false;
        isImpersonateOrganizationOpen = false;
        isKeyboardShortcutsOpen = false;
        isOrganizationSwitcherOpen = false;
        await tick();
        isUserMenuOpen = true;
    }

    async function stopImpersonating(): Promise<void> {
        isCommandOpen = false;
        organization.current = organizations[0]?.id;
        await goto(resolve('/(app)'));
    }

    async function toggleAssistantPanel(): Promise<void> {
        if (isAssistantPage) {
            await goto(assistantReturnHref);
            return;
        }

        if (!isAssistantOpen) {
            await loadAssistantPanel();
        }

        isAssistantOpen = !isAssistantOpen;
    }

    useMiddleware(async (ctx, next) => {
        await next();

        if (ctx.response?.headers.has('X-Result-Count') && ctx.response?.data !== null) {
            const resultCountHeaderValue = parseInt(ctx.response.headers.get('X-Result-Count') || '');

            ctx.response.meta.total = resultCountHeaderValue;

            if (typeof ctx.response?.data === 'object' && (ctx.response.data as { resultCount?: null | number }).resultCount === undefined) {
                (ctx.response.data as { resultCount?: null | number }).resultCount = !isNaN(resultCountHeaderValue) ? resultCountHeaderValue : null;
            }
        }
    });

    const queryClient = useQueryClient();
    const assistantAccessQuery = getAssistantAccessQuery({
        route: {
            get organizationId() {
                return organization.current;
            }
        }
    });
    let assistantAccess = $derived(assistantAccessQuery.data);
    let assistantAccessState = $derived(
        resolveAssistantAccessState(
            organization.current,
            assistantAccess,
            assistantAccessQuery.isPending,
            assistantAccessQuery.isError,
            assistantAccessQuery.isFetching
        )
    );
    let isAssistantEnabled = $derived(assistantAccessState !== 'disabled');
    const assistantConversationSharingQuery = getAssistantConversationSharingQuery({
        get enabled() {
            return assistantAccessState === 'available' && (isAssistantOpen || isAssistantPage);
        }
    });
    const updateAssistantConversationSharing = putAssistantConversationSharingMutation();
    const assistantProjectsQuery = getOrganizationProjectsQuery({
        enabled: () => assistantAccessState === 'available' && (isAssistantOpen || isAssistantPage),
        route: {
            get organizationId() {
                return organization.current;
            }
        }
    });
    let assistantProjects = $derived(
        (assistantProjectsQuery.data?.data ?? []).flatMap((project) =>
            project.id && project.name
                ? [
                      {
                          id: project.id,
                          name: project.name
                      }
                  ]
                : []
        )
    );

    setAssistantControls({
        ask: (prompt) => void askAssistant(prompt),
        enabled: () => isAssistantEnabled
    });

    let organizationUsageMonth = getUtcMonthKey();
    useInterval(() => ORGANIZATION_USAGE_ROLLOVER_CHECK_INTERVAL_MS, {
        callback: () => {
            const currentMonth = getUtcMonthKey();
            if (currentMonth === organizationUsageMonth) {
                return;
            }

            organizationUsageMonth = currentMonth;
            void invalidateOrganizationUsageQueries(queryClient, organization.current);
        },
        immediate: false
    });

    async function onMessage(
        json: string,
        organizationEventRefresher: OrganizationEventNotificationRefresher,
        projectStackRefresher: ProjectStackNotificationRefresher
    ) {
        const data: { message: unknown; type: WebSocketMessageType } = json ? JSON.parse(json) : null;

        if (!data?.type) {
            return;
        }

        document.dispatchEvent(
            new CustomEvent(data.type, {
                bubbles: true,
                detail: data.message
            })
        );

        if (data.type === 'PlanChanged') {
            await invalidateAssistantAccessQueries(queryClient);
        }

        if (isPlanOverageType(data)) {
            await invalidatePlanOverageQueries(queryClient, data.message);
        } else if (isUserMembershipChangedType(data)) {
            // Sent when a user is added to or removed from an organization (an invitation, or a member being removed).
            await invalidateUserMembershipQueries(queryClient, data.message, meQuery.data?.id);
        } else if (isEntityChangedType(data)) {
            switch (data.type) {
                case 'OrganizationChanged':
                    await invalidateOrganizationQueries(queryClient, data.message);
                    break;
                case 'PersistentEventChanged':
                    organizationEventRefresher.schedule(data.message.organization_id, data.message.change_type !== ChangeType.Removed);
                    await invalidatePersistentEventQueries(queryClient, data.message);
                    break;
                case 'ProjectChanged':
                    await invalidateProjectQueries(queryClient, data.message);
                    break;
                case 'SavedViewChanged':
                    await invalidateSavedViewQueries(queryClient, data.message);
                    break;
                case 'StackChanged':
                    organizationEventRefresher.schedule(data.message.organization_id, data.message.change_type !== ChangeType.Removed);
                    projectStackRefresher.schedule(data.message.project_id, data.message.change_type !== ChangeType.Removed);
                    await invalidateStackQueries(queryClient, data.message);
                    break;
                case 'TokenChanged':
                    await invalidateTokenQueries(queryClient, data.message);
                    break;
                case 'UserChanged': {
                    const currentUserAffected = await invalidateUserQueries(queryClient, data.message);
                    if (currentUserAffected) {
                        await invalidateAssistantAccessQueries(queryClient);
                    }
                    break;
                }
                case 'WebHookChanged':
                    await invalidateWebhookQueries(queryClient, data.message);
                    break;
                default:
                    await queryClient.invalidateQueries({
                        queryKey: [data.message.type]
                    });
                    break;
            }
        }
    }

    // Close Sidebar on page change on mobile
    let lastPage = $state(page.url.pathname);
    $effect(() => {
        if (lastPage === page.url.pathname) {
            return;
        }

        lastPage = page.url.pathname;
        if (sidebar.isMobile) {
            sidebar.setOpen(false);
        }
    });

    // Auth guard — re-check on navigation and token changes
    $effect(() => {
        const currentToken = accessToken.current;
        void page.url.pathname;

        if (!currentToken) {
            productTourCheckpoint.clear();
            queryClient.cancelQueries();
            queryClient.invalidateQueries();
            gotoLogin();
        }
    });

    $effect(() => {
        if (!isAssistantPage) {
            assistantContextBeforePage = getAssistantContext(assistantResourceContext, page.params.projectId);
        }
    });

    // After a failed stream, push messages use a WebSocket for the rest of the visit.
    let hasStreamFailed = $state(false);

    // Push messages + keyboard shortcuts — only depends on token, not navigation
    $effect(() => {
        const currentToken = accessToken.current;

        function handleKeydown(e: KeyboardEvent) {
            if (
                e.defaultPrevented ||
                e.ctrlKey ||
                e.metaKey ||
                e.altKey ||
                isCommandOpen ||
                isImpersonateOrganizationOpen ||
                isKeyboardShortcutsOpen ||
                isOrganizationSwitcherOpen ||
                isUserMenuOpen ||
                isEditableElement(e.target)
            ) {
                return;
            }

            if (isKeyboardShortcut(e, appKeyboardShortcuts.commandPalette)) {
                e.preventDefault();
                openCommandPalette();
                return;
            }

            if (isKeyboardShortcut(e, appKeyboardShortcuts.switchOrganization)) {
                e.preventDefault();
                void openOrganizationSwitcher();
                return;
            }

            if (isKeyboardShortcut(e, appKeyboardShortcuts.userMenu)) {
                e.preventDefault();
                void openUserMenu();
                return;
            }

            if (isKeyboardShortcut(e, appKeyboardShortcuts.allEvents)) {
                e.preventDefault();
                void goto(resolve('/(app)/event'));
                return;
            }

            if (isKeyboardShortcut(e, appKeyboardShortcuts.stacks)) {
                e.preventDefault();
                void goto(resolve('/(app)/stack'));
                return;
            }

            if (isAssistantEnabled && isKeyboardShortcut(e, appKeyboardShortcuts.assistant)) {
                e.preventDefault();
                void toggleAssistantPanel();
                return;
            }

            if (isKeyboardShortcut(e, appKeyboardShortcuts.keyboardShortcuts)) {
                e.preventDefault();
                void openKeyboardShortcuts();
            }
        }

        if (!currentToken) {
            return;
        }

        document.addEventListener('keydown', handleKeydown, {
            capture: true
        });

        const organizationEventRefresher = createOrganizationEventNotificationRefresher(queryClient);
        const projectStackRefresher = createProjectStackNotificationRefresher(queryClient);
        const onPushMessage = (json: string) => void onMessage(json, organizationEventRefresher, projectStackRefresher);
        const onPushOpen = (mayHaveMissedMessages: boolean) => {
            if (mayHaveMissedMessages) {
                queryClient.invalidateQueries();
                document.dispatchEvent(
                    new CustomEvent('refresh', {
                        bubbles: true,
                        detail: 'Push Connected'
                    })
                );
            }
        };

        let ws: undefined | WebSocketClient;
        if (hasStreamFailed || isLimitedToHttp1(getApiUrl('push'))) {
            ws = new WebSocketClient();
            ws.onMessage = (message) => onPushMessage(message.data);
            ws.onOpen = (_, isReconnect) => onPushOpen(isReconnect || hasStreamFailed);
        } else {
            new SseClient(currentToken, {
                onMessage: onPushMessage,
                onOpen: onPushOpen,
                onUnsupported: () => (hasStreamFailed = true)
            });
        }

        return () => {
            document.removeEventListener('keydown', handleKeydown, {
                capture: true
            });
            organizationEventRefresher.cancel();
            projectStackRefresher.cancel();
            ws?.close();
        };
    });

    function isEditableElement(target: EventTarget | null): boolean {
        if (!(target instanceof HTMLElement)) {
            return false;
        }

        return target.isContentEditable || ['INPUT', 'SELECT', 'TEXTAREA'].includes(target.tagName);
    }

    const meQuery = getMeQuery();
    const gravatar = getGravatarFromCurrentUser(meQuery);
    const isGlobalAdmin = $derived(!!meQuery.data?.roles?.includes('global'));

    const organizationsQuery = getOrganizationsQuery({});
    const organizations = $derived(organizationsQuery.data?.data ?? []);

    const impersonatingOrganizationId = $derived.by(() => {
        // Only consider impersonation if user data is loaded and user has organizations
        const userOrganizationIds = meQuery.data?.organization_ids;
        if (!isGlobalAdmin || !userOrganizationIds || userOrganizationIds.length === 0 || !organization.current) {
            return undefined;
        }

        const isUserOrganization = userOrganizationIds.includes(organization.current);
        return isUserOrganization ? undefined : organization.current;
    });

    const impersonatedOrganizationQuery = getOrganizationQuery({
        route: {
            get id() {
                return impersonatingOrganizationId;
            }
        }
    });
    const impersonatedOrganization = $derived(impersonatingOrganizationId ? impersonatedOrganizationQuery.data : undefined);

    const intercomAppId = $derived(PUBLIC_INTERCOM_APPID ?? '');
    const intercomTokenQuery = getIntercomTokenQuery();
    const shouldFetchIntercomOrganization = $derived(shouldLoadIntercomOrganization(intercomAppId, intercomTokenQuery.isSuccess));

    // Query for current organization details (for Intercom company data)
    const currentOrganizationQuery = getOrganizationQuery({
        route: {
            get id() {
                return shouldFetchIntercomOrganization ? organization.current : undefined;
            }
        }
    });
    const intercomOrganization = $derived(shouldFetchIntercomOrganization ? currentOrganizationQuery.data : undefined);

    function shouldRedirectToSetup(): boolean {
        const addOrganizationPath = resolve('/(app)/organization/add');
        return page.url.pathname !== addOrganizationPath && !page.url.pathname.startsWith(resolve('/(app)/system'));
    }

    // Keep selected organization synchronized with current memberships.
    $effect(() => {
        void page.url.pathname;

        if (!organizationsQuery.isSuccess) {
            return;
        }

        const hasOrganizations = organizations.length > 0;
        if (!hasOrganizations) {
            organization.current = undefined;

            if (shouldRedirectToSetup()) {
                goto(resolve('/(app)/organization/add'));
            }

            return;
        }

        const hasSelectedOrganization = !!organization.current && organizations.some((organizationItem) => organizationItem.id === organization.current);
        const hasInvalidImpersonatedOrganization = !!impersonatingOrganizationId && impersonatedOrganizationQuery.isError;
        if ((!hasSelectedOrganization && !impersonatingOrganizationId) || hasInvalidImpersonatedOrganization) {
            organization.current = organizations[0]!.id;
        }
    });

    const isImpersonating = $derived(!!impersonatedOrganization);
    const singleOrganization = $derived(!isGlobalAdmin && !isImpersonating && organizations.length === 1 ? organizations[0] : undefined);

    const savedViewsQuery = getSavedViewsQuery({
        route: {
            get organizationId() {
                return organization.current;
            }
        }
    });
    const savedViewOrderMutation = putUserSavedViewOrder({
        route: {
            get organizationId() {
                return organization.current;
            }
        }
    });

    async function saveSavedViewOrder(viewType: string, savedViewIds: string[]): Promise<void> {
        await savedViewOrderMutation.mutateAsync({
            saved_view_ids: savedViewIds,
            view_type: viewType
        });
    }

    const viewToHref: Record<string, string> = {
        events: resolve('/(app)/event'),
        sessions: resolve('/(app)/sessions'),
        stacks: resolve('/(app)/stack'),
        stream: resolve('/(app)/stream')
    };

    function buildSavedViewHref(savedView: SavedView): string {
        return savedViewHref(savedView);
    }

    const filteredRoutes = $derived.by(() => {
        const context: NavigationItemContext = {
            authenticated: isAuthenticated,
            impersonating: isImpersonating,
            user: meQuery.data
        };
        const allRoutes = routes().filter((route) => (route.show ? route.show(context) : true));
        const organizationSettingsHref = singleOrganization?.id
            ? resolve('/(app)/organization/[organizationId]/manage', {
                  organizationId: singleOrganization.id
              })
            : undefined;

        const savedViews = (savedViewsQuery.data ?? []).filter((savedView) => !isSavedViewDeleted(savedView));

        return allRoutes.map((route) => {
            if (organizationSettingsHref && route.group === 'Settings' && route.title === 'Organizations') {
                route = {
                    ...route,
                    href: organizationSettingsHref,
                    title: 'Organization'
                };
            }

            if (savedViews.length === 0) {
                return route;
            }

            if (route.group !== 'Dashboards') {
                return route;
            }

            const viewKey = Object.entries(viewToHref).find(([, href]) => href === route.href)?.[0];
            if (!viewKey) {
                return route;
            }

            const viewSavedViews = savedViews.filter((savedView: SavedView) => savedView.view_type === viewKey);
            if (viewSavedViews.length === 0) {
                return route;
            }

            const orderedIds = getPersonalSavedViewOrder(meQuery.data?.saved_view_orders, organization.current, viewKey);
            const orderedViews = resolvePersonalSavedViewOrder(viewSavedViews, orderedIds);

            const children = [
                ...orderedViews.map((savedView) => ({
                    href: buildSavedViewHref(savedView),
                    savedView: {
                        id: savedView.id,
                        isPrivate: !!savedView.user_id
                    },
                    title: savedView.name
                })),
                ...(route.children ?? [])
            ];

            return {
                ...route,
                children,
                view: viewKey
            };
        });
    });

    // Intercom configuration
    const intercomToken = $derived(intercomAppId ? intercomTokenQuery.data?.token : undefined);
    const intercomBootOptions = $derived(buildIntercomBootOptions(meQuery.data, intercomOrganization, intercomToken));
    let intercomUnreadCount = $state(0);
    const isChatEnabled = $derived(!!intercomAppId && !!intercomBootOptions);

    function onIntercomUnreadCountChange(unreadCount: number) {
        intercomUnreadCount = Math.max(0, unreadCount);
    }

    // These pages show Exie's empty state until the first event; while it shows, it replaces the setup notifications.
    const eventListRouteIds = new Set<null | string>([
        '/(app)/event',
        '/(app)/event/[slug=savedview]',
        '/(app)/stack',
        '/(app)/stack/[slug=savedview]',
        '/(app)/stream'
    ]);
    const isEventListPage = $derived(eventListRouteIds.has(page.route.id));
    const eventListOnboarding = useOrganizationOnboarding(() => organization.current, {
        enabled: () => isEventListPage
    });
    const isShowingExieEmptyState = $derived(isEventListPage && eventListOnboarding.isAwaitingFirstEvent);
    useFirstEventToast({
        getEventsHref: () => (page.route.id?.startsWith('/(app)/event') ? undefined : resolve('/(app)/event')),
        getOrganizationId: () => organization.current,
        hasReceivedEvents: () => eventListOnboarding.hasReceivedEvents,
        isAwaitingFirstEvent: () => eventListOnboarding.isAwaitingFirstEvent,
        isOnEmptyStatePage: () => isEventListPage
    });
    const setupPath = resolve('/(app)/organization/add');
    const isSetupPage = $derived(page.url.pathname === setupPath);
    const suppressAutomaticProductTours = $derived(isProductTourSetupRoute(page.route.id));
    const isProductTourNavigationOverlayOpen = $derived(
        isCommandOpen || isImpersonateOrganizationOpen || isKeyboardShortcutsOpen || isOrganizationSwitcherOpen || isUserMenuOpen
    );
    const isAnyProductTourOverlayOpen = $derived(isAssistantOpen || isProductTourNavigationOverlayOpen);

    $effect(() => {
        if (assistantAccessQuery.isSuccess && !isAssistantEnabled) {
            isAssistantOpen = false;
        }
    });

    $effect(() => {
        if (isAssistantPage) {
            void loadAssistantPanel();
        }
    });
</script>

{#snippet setupShell()}
    <div class="flex min-h-dvh w-full flex-col">
        <SetupTopBar canCancel={organizations.length > 0} emailAddress={meQuery.data?.email_address} />
        <main class="flex w-full flex-1 justify-center px-4 py-6 sm:py-10">
            <div
                class="w-full"
                in:fade={{
                    delay: 150,
                    duration: 150
                }}
                out:fade={{
                    duration: 150
                }}
            >
                {@render children()}
            </div>
        </main>
    </div>
{/snippet}

{#snippet appShell(openChat: () => void)}
    <Navbar
        assistantEnabled={isAssistantEnabled}
        isAssistantOpen={isAssistantOpen || isAssistantPage}
        openCommand={openCommandPalette}
        toggleAssistant={() => void toggleAssistantPanel()}
    />
    <Sidebar bind:ref={sidebarElement} routes={filteredRoutes} onSavedViewOrderChange={saveSavedViewOrder}>
        {#snippet header()}
            <SidebarOrganizationSwitcher
                bind:impersonateDialogOpen={isImpersonateOrganizationOpen}
                isLoading={organizationsQuery.isLoading}
                {organizations}
                {impersonatedOrganization}
                bind:open={isOrganizationSwitcherOpen}
                bind:currentOrganizationId={organization.current}
                {isGlobalAdmin}
            />
        {/snippet}

        {#snippet footer()}
            <SidebarUser
                {isChatEnabled}
                isLoading={meQuery.isLoading}
                user={meQuery.data}
                {gravatar}
                {organizations}
                {openChat}
                {openKeyboardShortcuts}
                openGuidedTours={() => openGuidedTours()}
                {intercomUnreadCount}
                bind:open={isUserMenuOpen}
            />
        {/snippet}
    </Sidebar>
    <div class="flex h-screen min-w-0 flex-1 flex-col overflow-hidden pt-16">
        <div
            class={[
                'text-secondary-foreground flex min-h-0 min-w-0 flex-1 flex-col',
                isAssistantPage ? 'overflow-hidden' : 'scrollbar-gutter-stable overflow-x-hidden overflow-y-auto'
            ]}
        >
            <main class={isAssistantPage ? 'flex min-h-0 flex-1 flex-col' : 'flex-1 px-4 pt-4'}>
                <NavigationCommand
                    askExie={askAssistant}
                    bind:open={isCommandOpen}
                    {isChatEnabled}
                    isExieEnabled={isAssistantEnabled}
                    {isGlobalAdmin}
                    {isImpersonating}
                    {openChat}
                    openExie={openAssistantPanel}
                    {openImpersonateOrganization}
                    {openKeyboardShortcuts}
                    {openOrganizationSwitcher}
                    {openUserMenu}
                    openGuidedTours={() => openGuidedTours()}
                    {organizations}
                    resetKey={commandResetKey}
                    routes={filteredRoutes}
                    {stopImpersonating}
                />
                <KeyboardShortcutsDialog assistantEnabled={isAssistantEnabled} bind:open={isKeyboardShortcutsOpen} />

                <Notifications />

                {#if AssistantPanel && (isAssistantEnabled || isAssistantPage)}
                    <AssistantPanel
                        accessMessage={assistantAccess?.message}
                        accessState={assistantAccessState}
                        collapseHref={isAssistantPage ? assistantReturnHref : undefined}
                        context={assistantContext}
                        conversationSharing={assistantConversationSharingQuery.data}
                        onConversationSharingChange={(enabled) =>
                            updateAssistantConversationSharing.mutateAsync({
                                enabled
                            })}
                        expandHref={!isAssistantPage ? assistantExpandHref : undefined}
                        bind:open={isAssistantOpen}
                        minimumPlanId={assistantAccess?.minimum_plan_id}
                        mode={isAssistantPage ? 'page' : 'sheet'}
                        onAccessChanged={() => invalidateAssistantAccessQueries(queryClient)}
                        onCollapse={() => (isAssistantOpen = true)}
                        onRetryAccess={async () => {
                            await assistantAccessQuery.refetch();
                        }}
                        organizationId={organization.current}
                        path={assistantPath}
                        promptRequest={assistantPromptRequest}
                        projectId={assistantProjectId}
                        projects={assistantProjects}
                        projectsLoaded={assistantProjectsQuery.isSuccess}
                        userId={meQuery.data?.id}
                    />
                {/if}

                {#if !isAssistantPage}
                    {#if showOrganizationNotifications.current}
                        <OrganizationNotifications
                            {isChatEnabled}
                            ignoreSetupPrompts={isShowingExieEmptyState}
                            {openChat}
                            {requiresPremium}
                            premiumFeatureName={premiumPage.current}
                            class="mb-4"
                        />
                    {/if}

                    <div
                        in:fade={{
                            delay: 150,
                            duration: 150
                        }}
                        out:fade={{
                            duration: isAssistantPage ? 0 : 150
                        }}
                    >
                        {@render children()}
                    </div>
                {/if}
            </main>

            {#if !isAssistantPage}
                <Footer></Footer>
            {/if}
        </div>
    </div>
{/snippet}

{#if isAuthenticated}
    <ProductTourHost
        {assistantAccess}
        bind:this={productToursComponent}
        closeOverlays={closeProductTourOverlays}
        currentUser={meQuery.data}
        isAnyOverlayOpen={isAnyProductTourOverlayOpen}
        {isImpersonating}
        isMobile={sidebar.isMobile}
        isNavigationOverlayOpen={isProductTourNavigationOverlayOpen}
        isSetupPage={suppressAutomaticProductTours}
        openAssistant={openAssistantPanel}
        organizationCreatedUtc={organizations.find((organizationItem) => organizationItem.id === organization.current)?.created_utc}
        organizationId={organization.current}
        pathname={page.url.pathname}
        setMobileNavigationOpen={(open) => (sidebar.isMobile ? sidebar.setOpenMobile(open) : sidebar.setOpen(open))}
        stateSettled={meQuery.isSuccess &&
            organizationsQuery.isSuccess &&
            (!organization.current || assistantAccessQuery.isSuccess || assistantAccessQuery.isError)}
    />
    <IntercomShell
        appId={intercomAppId || undefined}
        bootOptions={intercomBootOptions}
        onUnreadCountChange={onIntercomUnreadCountChange}
        routeKey={getIntercomRouteKey(page.route.id, page.url.pathname)}
    >
        {#snippet children(openChat)}
            {#if isSetupPage}
                {@render setupShell()}
            {:else}
                {@render appShell(openChat)}
            {/if}
        {/snippet}
    </IntercomShell>

    <ChangePlanDialogHost />
    <UpgradeRequiredDialog />
    <TaskPanel />
{/if}

<Telemetry
    authenticated={isAuthenticated}
    userId={isAuthenticated ? meQuery.data?.email_address : undefined}
    userName={isAuthenticated ? meQuery.data?.full_name : undefined}
/>
