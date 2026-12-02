const LEGACY_STACK_VIEWS = new Set(['frequent', 'new', 'recent', 'users']);

/** Primary public bookmarks from the old UI. Unknown routes remain unknown. */
export function canonicalAppUrl(source: URL): URL {
    const url = new URL(source);
    if (url.hash.startsWith('#!/') || url.hash.startsWith('#/')) {
        const route = url.hash.replace(/^#!?/, '');
        // Never interpret a protocol-relative hash as another origin.
        if (!route.startsWith('//')) {
            const legacy = new URL(route, url.origin);
            legacy.searchParams.forEach((value, key) => url.searchParams.set(key, value));
            url.pathname = legacy.pathname;
            url.hash = legacy.hash;
        }
    }

    const path = url.pathname.replace(/\/$/, '') || '/';
    const tab = url.searchParams.get('tab');

    if (path === '/account/manage' && tab === 'notifications') {
        url.pathname = '/account/notifications';
        url.searchParams.delete('tab');
        const projectId = url.searchParams.get('projectId');
        if (projectId) {
            url.searchParams.set('project', projectId);
            url.searchParams.delete('projectId');
        }
    }

    const organization = /^\/organization\/([^/]+)\/manage$/.exec(path);
    if (organization && tab === 'billing') {
        url.pathname = `/organization/${organization[1]}/billing`;
        url.searchParams.delete('tab');
    }

    // The old UI sent session events and every session-typed dashboard to its Sessions page.
    const scopedSessions = /^\/(project|organization)\/([^/]+)\/session\/(?:frequent|recent|new|users|events|timeline|dashboard)$/.exec(path);
    const isGlobalSessions = /^\/(?:session\/events|type\/session\/(?:frequent|recent|new|users|events|timeline|dashboard))$/.test(path);
    if (scopedSessions) {
        // The scoped dashboard selects the resource's organization before opening Sessions.
        const [, scope, id] = scopedSessions;
        url.pathname = `/${scope}/${id}/dashboard`;
        url.searchParams.set('view', 'sessions');
    } else if (isGlobalSessions) {
        url.pathname = '/sessions';
    }

    // The old UI served every dashboard globally, per type, per project, and per organization.
    const dashboard = /^(?:\/(project|organization)\/([^/]+))?(?:\/(?:type\/)?([^/]+))?\/(frequent|recent|new|users|events|timeline|dashboard)$/.exec(path);
    if (dashboard && !scopedSessions && !isGlobalSessions) {
        const [, scope, id, encodedType, view] = dashboard;
        const type = encodedType === undefined ? undefined : decodeURIComponent(encodedType);
        // Global typed dashboards were /type/{type}/{view}; other unscoped two-segment paths are not dashboards.
        const isDashboardRoute = scope !== undefined || type === undefined || path.startsWith('/type/');
        // Organization users is a current page; only its typed form is the old Most Users dashboard.
        const isCurrentPage = scope === 'organization' && view === 'users' && !type;
        if (isDashboardRoute && !isCurrentPage) {
            if (type) url.searchParams.set('type', type);
            const showStacks = LEGACY_STACK_VIEWS.has(view!);
            if (scope) {
                url.pathname = `/${scope}/${id}/dashboard`;
                if (showStacks) url.searchParams.set('view', 'stacks');
            } else {
                url.pathname = showStacks ? '/stack' : '/event';
            }
        }
    }

    const statusReport = /^(?:\/(project|organization)\/([^/]+))?\/status\/(regressed|fixed|snoozed|ignored|discarded)$/.exec(path);
    if (statusReport) {
        const [, scope, id, status] = statusReport;
        url.searchParams.set('status', status!);
        if (scope) {
            url.pathname = `/${scope}/${id}/dashboard`;
            url.searchParams.set('view', 'stacks');
        } else {
            url.pathname = '/stack';
        }
    }

    if (/^\/project\/[^/]+\/manage$/.test(path) && tab === 'integrations') {
        url.pathname = path.replace(/\/manage$/, '/integrations');
        url.searchParams.delete('tab');
    }

    // Action routes show a confirmation before changing stack state.
    url.pathname = url.pathname.replace(/^(\/stack\/[^/]+)\/stop-notifications\/?$/, '$1/ignored');
    return url;
}

/** Social sign-in popups return to the origin. Leave the response available to the opener. */
export function isSignInCallback(url: URL): boolean {
    if (url.pathname !== '/') return false;
    const hash = new URLSearchParams(url.hash.slice(1));
    return ['code', 'error', 'access_token'].some((key) => url.searchParams.has(key) || hash.has(key));
}
