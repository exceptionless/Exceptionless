---
title: "What's new in Exceptionless 9.0"
navTitle: "What's new"
description: "Exceptionless 9.0 for returning users: the new app, saved views, Exie, the MCP server, environments, Microsoft sign-in, and where things moved."
sources:
  - src/Exceptionless.Web/ClientApp/src/lib/features/navigation/legacy-links.ts
  - src/Exceptionless.Web/ClientApp/src/hooks.ts
  - src/Exceptionless.Web/ClientApp/src/routes/(app)/routes.svelte.ts
  - src/Exceptionless.Web/ClientApp/src/routes/(app)/(components)/layouts/sidebar-user.svelte
  - src/Exceptionless.Web/ClientApp/src/routes/(app)/account/routes.svelte.ts
  - src/Exceptionless.Web/ClientApp/src/routes/(app)/project/[projectId]/routes.svelte.ts
  - src/Exceptionless.Web/ClientApp/src/lib/features/shared/keyboard-shortcuts.ts
  - src/Exceptionless.Web/ClientApp/src/lib/features/shared/components/date-range-picker/date-range-picker.svelte
  - src/Exceptionless.Web/ClientApp/src/lib/features/assistant/components/assistant-fix-button.svelte
  - src/Exceptionless.Web/ClientApp/src/routes/(auth)/oauth/authorize/+page.svelte
  - src/Exceptionless.Web/ClientApp/src/routes/(app)/organization/add/+page.svelte
  - src/Exceptionless.Web/ClientApp/src/routes/(app)/project/[projectId]/configure/+page.svelte
  - src/Exceptionless.Web/ClientApp/src/lib/features/onboarding/components/agent-setup-menu.svelte
  - src/Exceptionless.Web/ClientApp/src/lib/features/onboarding/components/getting-started-checklist.svelte
  - src/Exceptionless.Web/ClientApp/src/lib/features/organizations/components/organization-notifications.svelte
  - src/Exceptionless.Core/Seed/predefined-saved-views.json
  - src/Exceptionless.Core/Models/Event.cs
  - src/Exceptionless.Core/Configuration/AuthOptions.cs
  - src/Exceptionless.Core/Authorization/AuthorizationRoles.cs
  - src/Exceptionless.Core/Migrations/010_AddEventEnvironment.cs
  - src/Exceptionless.Web/Api/Handlers/AuthHandler.cs
  - src/Exceptionless.Web/Api/Endpoints/AuthEndpoints.cs
  - src/Exceptionless.Web/Assistant/AssistantAccessService.cs
  - src/Exceptionless.Web/Assistant/AssistantToolDefinitions.cs
  - src/Exceptionless.Web/Assistant/AssistantConfirmation.cs
  - src/Exceptionless.Web/Assistant/AssistantSystemPrompt.cs
  - src/Exceptionless.Web/Mcp/ExceptionlessMcpTools.cs
  - src/Exceptionless.Web/Mcp/ExceptionlessMcpTools.SavedViews.cs
  - src/Exceptionless.Core/Services/OAuthService.cs
  - src/Exceptionless.Web/Security/TrustedForwardedHeadersOptions.cs
  - src/Exceptionless.Web/Program.cs
  - src/Exceptionless.Web/appsettings.yml
  - Dockerfile
  - docker/docker-compose.yml
  - Exceptionless.Net:src/Platforms/Exceptionless.AspNetCore/ExceptionlessExtensions.cs
  - Exceptionless.JavaScript:packages/react-native/package.json
---

# What's new in Exceptionless 9.0

Exceptionless 9.0 replaces the classic app with the new one. During the 8.x releases the new app ran as a preview at
`/next` next to the classic app, and several of the features below arrived there first. If you last used the classic
app, everything on this page is new to you.

Your data, projects, API keys, and clients carry over. The event submission endpoints are unchanged, so apps that send
events today keep working without a client update.

## A new app

The new app is now the only app, served at the root of the site. The classic app and the `/next` preview are gone. Links
that start with `/next` aren't redirected; remove `/next` from them.

- **Your old links still work.** Bookmarks to classic dashboards, account notification settings, organization billing,
  and project integrations open the matching page in the new app. See [Where things moved](#where-things-moved).
- **Command palette.** Press <kbd>/</kbd> to search events and stacks, jump to a page, switch organizations, or run an
  action.
- **Keyboard shortcuts.** Press <kbd>?</kbd> to see them all. For example, <kbd>I</kbd> opens **Stacks**, <kbd>E</kbd>
  opens **Events**, and <kbd>A</kbd> opens Exie.
- **Guided tours.** Short walkthroughs of setup and investigation. Start one from **Help** > **Guided Tours** in your
  user menu.
- **Light and dark themes.** Pick one, or follow your system setting, on your account's **Appearance** page.

See [Navigating the app](/docs/navigation/).

## Guided setup

- **First run.** After you sign up, **Set up Exceptionless** asks for your app's name and your organization's name, then
  opens **Client Setup**. Until the first event arrives, the app brings you back there.
- **Client Setup.** Pick your platform to see its setup steps with your API key filled in. The page listens for your
  first event, shows tips under **Not seeing anything?** if it takes a while, and can add sample data with **Explore
  with sample data**.
- **Set up with your agent.** Copy a setup prompt for your coding agent, or open Cursor, Claude, or ChatGPT with it
  filled in. The prompt points the agent at [exceptionless.com/setup.md](https://exceptionless.com/setup.md).
- **Exie's checklist.** New organizations get a checklist on **Stacks** and **Events** with the next steps, such as
  verifying your email and reviewing notifications.

See [Quickstart](/docs/getting-started/).

## Saved views replace the fixed dashboards

The classic app had a fixed set of dashboards for each event type: a dashboard, most frequent, new, and recent. The new
app has three pages, **Stacks**, **Events**, and **Sessions**, and each one shows a saved view: a filter, a time range,
a sort order, and the columns and charts to show.

Every organization starts with built-in views that cover the classic dashboards:

- **Stacks**: All, New Errors This Week, Most Frequent Errors, Most Frequent Logs, Most Frequent 404s, and Most Used
  Features.
- **Events**: All, Errors, and Logs.
- **Sessions**: All.

Change the filter or date range, then save your own view. Views are shared with the organization unless you mark them
**Private**, and they appear in the sidebar under their page. The project and date range are filters on each view, and
they are saved with it, instead of a global picker at the top of the app. See [Saved views](/docs/saved-views/).

### Act on everything that matches a filter

On **Stacks** and **Events**, select every row on the page, then **Select all** to cover every stack or event that
matches the filter. Stacks can then be marked fixed, snoozed, ignored, or deleted together, and events deleted. The work
runs as a background task with its progress at the bottom of the app. See
[Bulk actions](/docs/managing-stacks/#bulk-actions) and [Delete events](/docs/events/#delete-events).

### Custom date ranges

Choose **Custom range** in the date filter to pick dates on a calendar or type them into **From** and **To** fields on
the **Absolute** tab. The **Relative** tab keeps the date math expressions, such as `now-7d`. The quick ranges, from
**Last 15 minutes** to **Last 90 days**, still apply with one click. See
[Filtering and searching](/docs/filtering-and-searching/).

## Better grouping, on its own

Errors, log messages, and 404s are grouped much better, and you don't have to do anything to get it. Your stacks keep
their links, status, and history.

- **Errors are grouped by the code that caused them** on every platform, including JavaScript, Java, Python, Go, PHP, and
  Ruby. A new build, a minified script, or another browser no longer splits a stack.
- **Log messages are grouped by kind.** Each kind of message is its own stack, and messages that only differ in a name or
  a number share one.
- **Duplicates are found for you.** When two stacks look like one problem, Exceptionless says why, and you can merge them
  with one click. You can separate them again at any time.
- **You can ask why.** **Stack options** > **Grouping** says which events belong to a stack.
- **Rules, if you want them.** Change how a kind of event is grouped, and test the change on your recent errors first.

See [Stacking](/docs/concepts/stacking/) and [Merge stacks](/docs/managing-stacks/#merge-stacks).

## Exie, the AI assistant

Exie is an assistant built into the app. Ask it which errors matter this week, what changed after a release, or why a
stack keeps happening. It searches your stacks, looks up their events, counts events over time, and reads stack traces.
When you ask it to, it also marks a stack fixed, snoozes or ignores it, marks it critical, or adds a reference link. It
can create and manage saved views too. Exie is instructed to change data only when you ask for that exact change.
Deleting a saved view or updating a shared view also requires confirmation in your next message. Creating a view or
updating a private view doesn't require this extra step. See [Saved views](/docs/saved-views/#ask-exie).

- Open it in a side panel with **Ask Exie** in the top bar or <kbd>A</kbd>, or full page with **Exie** in the sidebar.
- On a stack, **Fix** starts a conversation with Exie about that error.
- In 9.0, Exie shows each lookup and change as it works, lets you stop, retry, or edit a question, and keeps recent
  chats in your browser.

Exie is on Medium plans and up, and is available during an eligible [free trial](/docs/organizations/#free-trial) after
email verification. See [Exie](/docs/ai/exie/).

## Plans and trials

All paid plans now include unlimited projects and users. Eligible accounts can start with a no-card free trial when
trials are enabled; the default is 14 days. If you don't subscribe, the organization moves to Free when the trial ends.
See [Organizations and billing](/docs/organizations/#free-trial) for eligibility, allowances, and what happens at
expiry.

The Free plan banner is gone. Instead, the app shows a notice when something needs attention: a usage warning at 80% of
the monthly event limit, a reminder in the last 3 days of a trial, and a one-time notice when a trial ends. You can
dismiss each of them.

## The MCP server and connected apps

The Exceptionless MCP server lets your coding agent, such as Claude Code or Codex, work with your Exceptionless data on
every plan. The agent signs in through your browser: you approve the request, choose the organizations it can use, and
choose what it can do. It can read projects, stacks, events, and saved views. Changing stacks needs `stacks:write`;
creating, updating, or deleting saved views needs `saved-views:write`. Leave both write permissions off for read-only
access. Existing connections need to request and approve the new saved-view scopes before using those tools.

- **AI Tools** in your user menu shows the setup command for each agent.
- The **Applications** page in your account lists the apps you've connected, and lets you revoke them.

See [MCP server](/docs/ai/mcp-server/) and [AI privacy and security](/docs/ai/privacy/).

## Environments

Events can now carry a top-level `environment`, such as `production` or `staging`. **Stacks**, **Events**, and
**Sessions** have an **Environment** filter, including **Unspecified** for events without one, and the filter is saved
with your views. Environments don't split stacks: one error in staging and production is still one stack with one
status. See [Environments](/docs/environments/) for how to send it.

A project's new **Environments** settings tab lists the environments it uses. From there you can discard events from
environments you don't list, such as a developer's machine, and turn notifications on or off per environment. See
[Manage a project's environments](/docs/environments/#manage-a-projects-environments).

## JavaScript source maps

Exceptionless downloads public source maps for minified JavaScript errors and shows the original file names, functions,
and lines in the stack trace. For maps that are private or not published with your scripts, choose **Manage source
maps** on the project's **Settings** page and upload them, or upload them from CI with a project-scoped token. See
[Source maps](/docs/clients/javascript/source-maps/).

## Sign-in changes

- **Microsoft sign-in** replaces Windows Live. If you used Windows Live before, sign in to your existing account first
  (with your password, Google, or GitHub, or use **Forgot password?** on the login page), then connect **Microsoft** on
  your account's **External Logins** page. Microsoft doesn't confirm who owns an email address, so a Microsoft sign-in
  never joins an existing account by email alone. New accounts created with Microsoft confirm their email address.
- **Facebook sign-in is gone.** If you signed in with Facebook, sign in with Google or GitHub using the same email
  address, or use **Forgot password?** on the login page to set a password.

Manage your logins on your account's **External Logins** page.

## API changes

- **API reference.** The interactive reference is at `/docs` on the API host, for example
  `https://api.exceptionless.io/docs`, with the OpenAPI document at `/docs/v2/openapi.json`. Choose **Help** > **API
  Reference** in your user menu to open it.
- **OAuth access tokens.** Besides API keys and user tokens, the REST API accepts OAuth access tokens issued to apps you
  connect, limited by scopes such as `projects:read`, `stacks:read`, `stacks:write`, and `events:read`. See
  [Authentication](/docs/api/authentication/).
- **Environment.** Events accept and return a top-level `environment` string, and webhook payloads include it. A valid
  root `environment` is no longer stored as `data.environment`. See the [event format](/docs/reference/event-format/).
- **Saved views.** Saved views have their own endpoints under `/api/v2/organizations/{organizationId}/saved-views` and
  `/api/v2/saved-views/{id}`.
- **Sign-in endpoints.** `POST /api/v2/auth/microsoft` replaces `/api/v2/auth/live`, and `/api/v2/auth/facebook` is
  removed.

## Clients

The current clients are Exceptionless.Net 6.2.0 and Exceptionless.JavaScript 3.2.1.

- **.NET 6.2.** The `Exceptionless.AspNetCore`, `Exceptionless.Extensions.Hosting`, and
  `Exceptionless.Extensions.Logging` packages require .NET 8 or later. ASP.NET Core setup uses
  `builder.AddExceptionless()` and `app.UseExceptionless()`; `app.UseExceptionless(Configuration)` is gone. See
  [Upgrading the .NET client](/docs/clients/dotnet/upgrading/).
- **JavaScript 3.2.** Adds `@exceptionless/react-native` for React Native and Expo apps. See
  [React Native and Expo](/docs/clients/javascript/guides/react-native/).
- **Agent skills.** Both client repositories include an agent skill that teaches coding agents how to set up the client.
  See [Coding agents](/docs/ai/coding-agents/).

## Self-hosting

- **Runtime.** Exceptionless runs on .NET 11 and Elasticsearch 8.19. The Docker images and Compose files use
  `exceptionless/elasticsearch:8.19.22`.
- **One app.** The `app` and all-in-one images serve only the new app.
- **Trusted reverse proxies.** The API now accepts `X-Forwarded-For` and `X-Forwarded-Proto` only from loopback or from
  proxies you list under `ForwardedHeaders` (`KnownProxies` or `KnownNetworks`). If a reverse proxy or load balancer
  sits in front of the API on another host, configure it before you upgrade, or client IPs and HTTPS detection will be
  wrong. Don't set `ASPNETCORE_FORWARDEDHEADERS_ENABLED`; the API refuses to start when it's enabled. See
  [Reverse proxies and HTTPS](/docs/self-hosting/reverse-proxy/).
- **Login providers.** Microsoft sign-in still reads `MicrosoftId` and `MicrosoftSecret` from the OAuth connection
  string. `FacebookId` and `FacebookSecret` are no longer used. See [Configuration](/docs/self-hosting/configuration/).
- **Environments migration.** A migration adds the `environment` field to existing event indexes. Let it finish before
  the new API and job instances process events.
- **AI features.** Exie needs an `Assistant` endpoint, model, and API key, and the MCP server uses the built-in OAuth
  server. See [AI features](/docs/self-hosting/ai/).

To upgrade, follow [Upgrading a self-hosted instance](/docs/self-hosting/upgrading-self-hosted-instance/).

## Where things moved {#where-things-moved}

| In the classic app                             | In 9.0                                                                                                                                             |
| ---------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------- |
| Most frequent and new dashboards               | **Stacks**, with a saved view for each kind of event                                                                                               |
| Dashboard and recent (timeline) pages          | **Events**                                                                                                                                         |
| Sessions dashboard                             | **Sessions**                                                                                                                                       |
| Project and date pickers at the top of the app | Filters on each page, saved with the view                                                                                                          |
| Download & Configure Client                    | **Client Setup**, in the project's actions menu under **Settings** > **Projects**                                                                  |
| Project settings tabs                          | Project pages: **General**, **API Keys**, **Settings**, **Environments**, **Configuration**, **Integrations**, **Stack Management**, and **Usage** |
| My Account                                     | **Account**, **Notifications**, and **AI Tools** in your user menu                                                                                 |
| Organization billing tab                       | **Billing** in your user menu                                                                                                                      |

## Ask Exie

```prompt exie
What are my top errors this week?
```

```prompt exie
Which stacks regressed in the last 7 days?
```

With the [MCP server](/docs/ai/mcp-server/) connected, your coding agent can do the same:

```prompt agent
Find the most frequent open error in my Exceptionless project, fix it in this codebase, and mark the stack fixed.
```
