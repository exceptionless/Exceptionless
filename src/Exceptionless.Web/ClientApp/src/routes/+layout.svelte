<script lang="ts">
    import type { Snippet } from 'svelte';

    import { beforeNavigate, goto } from '$app/navigation';
    import { resolve } from '$app/paths';
    import { page } from '$app/state';
    import { type FetchClientContext, ProblemDetails, setAccessTokenFunc, setBaseUrl, setRequestOptions, useMiddleware } from '@foundatiofx/fetchclient';
    import { error, isHttpError } from '@sveltejs/kit';
    import { QueryClient, QueryClientProvider } from '@tanstack/svelte-query';
    import { SvelteQueryDevtools } from '@tanstack/svelte-query-devtools';
    import { ModeWatcher } from 'mode-watcher';

    import * as Sidebar from '#comp/ui/sidebar/index.ts';
    import { Toaster } from '#comp/ui/sonner/index.ts';
    import { accessToken } from '#features/auth/index.svelte.ts';
    import { handleUnexpectedUnauthorized } from '#features/auth/unauthorized.ts';
    import { canonicalAppUrl } from '#features/navigation/legacy-links.ts';
    import { getVisibleUrl } from '#features/navigation/visible-url.ts';
    import { buildServiceStatusUrl, createServiceStatusRedirector } from '#features/status/service-status-redirect.ts';
    import { hasToken } from '#lib/telemetry/index.ts';

    import '../app.css';

    import { getApiUrl, getServerUrl } from '#shared/api/urls.ts';

    import { routes } from './routes.svelte';

    interface Props {
        children: Snippet;
    }

    let { children }: Props = $props();

    beforeNavigate(({ cancel, shallow, to, type }) => {
        if (shallow && type === 'goto') {
            return;
        }

        if (!to || to.url.origin !== page.url.origin) {
            return;
        }
        const canonical = canonicalAppUrl(to.url);
        if (canonical.href !== to.url.href) {
            cancel();
            void goto(canonical, {
                // A followed link needs its own history entry; Back/Forward must reuse the existing entry.
                replace: type === 'popstate'
            });
        }
    });

    setBaseUrl(getApiUrl());
    setRequestOptions({
        errorCallback: (response) => {
            // Empty error bodies still need their HTTP status for the query retry policy.
            if (response.problem) {
                response.problem.status ??= response.status;
            }
            throw response.problem ?? response;
        },
        timeout: 5000
    });
    setAccessTokenFunc(() => accessToken.current);

    const redirectToServiceStatus = createServiceStatusRedirector({
        checkHealth: async () => {
            const response = await fetch(getServerUrl('health'), {
                cache: 'no-store',
                signal: AbortSignal.timeout(5000)
            });
            return response.ok;
        },
        navigate: async () => {
            const url = getVisibleUrl();
            if (url.pathname.startsWith(resolve('/status'))) {
                return;
            }

            await goto(buildServiceStatusUrl(resolve('/status'), url), {
                replace: true
            });
        }
    });

    useMiddleware(async (ctx: FetchClientContext, next: () => Promise<void>) => {
        await next();

        const status = ctx.response?.status;
        if (status === undefined) {
            return;
        }

        if (handleUnexpectedUnauthorized(status, ctx.options.expectedStatusCodes)) {
            return;
        } else if (status === 404 && !ctx.options.expectedStatusCodes?.includes(404)) {
            throw error(404, 'Not found');
        } else if ([0, 408, 503].includes(status) && !ctx.options.expectedStatusCodes?.includes(status)) {
            if (page.url.pathname.startsWith(resolve('/status'))) {
                return;
            }

            await redirectToServiceStatus();
        }
    });

    // Pages that are not navigation items. A <title> in the page itself would be overwritten by the effect below.
    const unlistedPageTitles: Record<string, string> = {
        '/(app)/organization/add': 'Set up Exceptionless',
        '/(app)/project/[projectId]/configure': 'Send events',
        '/(auth)/signup': 'Sign up'
    };

    const managedTitlePrefixes = [resolve('/(app)/stack'), resolve('/(app)/event'), resolve('/(app)/stream')];

    $effect(() => {
        // Skip title for pages that manage their own (stacks, events, stream with saved views)
        if (managedTitlePrefixes.some((prefix) => page.url.pathname === prefix || page.url.pathname.startsWith(prefix + '/'))) {
            return;
        }

        const title = routes().find((route) => page.url.pathname === route.href)?.title ?? (page.route.id ? unlistedPageTitles[page.route.id] : undefined);
        document.title = title ? `${title} - Exceptionless` : 'Exceptionless';
    });

    const queryClient = new QueryClient({
        defaultOptions: {
            queries: {
                retry: (failureCount, error) => {
                    // The response middleware also raises Svelte HTTP errors for missing resources.
                    if (isHttpError(error, 404)) {
                        return false;
                    }

                    if (failureCount > 2) {
                        return false;
                    }

                    if (error instanceof ProblemDetails) {
                        const status = error.status;

                        // Never retry auth / obvious client bugs
                        if (!status) {
                            return true;
                        }

                        if ([400, 401, 403, 404, 410, 422, 426].includes(status)) {
                            return false;
                        }

                        // Retry "likely transient" errors
                        if (status === 408 || status === 429 || (status >= 500 && status < 600)) {
                            return true;
                        }

                        // Default: no retry
                        return false;
                    }

                    return true;
                },
                staleTime: 5 * 60 * 1000
            }
        }
    });
</script>

<svelte:head>
    {#if hasToken(page.url.href)}
        <!-- Same-origin requests would otherwise send the token in this page's URL to the API and its logs. -->
        <meta name="referrer" content="strict-origin" />
    {/if}
</svelte:head>

<div class="bg-background text-foreground">
    <ModeWatcher defaultMode="dark" />

    <QueryClientProvider client={queryClient}>
        <Sidebar.Provider>
            {@render children()}
        </Sidebar.Provider>

        <SvelteQueryDevtools />
    </QueryClientProvider>

    <Toaster position="bottom-right" />
</div>
