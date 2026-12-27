---
title: "Notifications"
metaTitle: "Exceptionless email and Slack notifications"
description: "Get an email or Slack message when a new error, critical error, or regression happens, and a daily summary of each project's errors."
keywords:
  - "mute"
  - "unsubscribe"
  - "stop emails"
  - "alerts"
sources:
  - src/Exceptionless.Web/ClientApp/src/routes/(app)/account/notifications/+page.svelte
  - src/Exceptionless.Web/ClientApp/src/lib/features/projects/components/user-notification-settings-form.svelte
  - src/Exceptionless.Web/ClientApp/src/lib/features/projects/components/rate-notifications.svelte
  - src/Exceptionless.Web/ClientApp/src/lib/features/projects/components/integration-notification-settings-form.svelte
  - src/Exceptionless.Web/ClientApp/src/routes/(app)/project/[projectId]/integrations/+page.svelte
  - src/Exceptionless.Web/ClientApp/src/routes/(app)/project/[projectId]/manage/+page.svelte
  - src/Exceptionless.Web/ClientApp/src/lib/features/stacks/components/stack-options-dropdown-menu.svelte
  - src/Exceptionless.Core/Pipeline/070_QueueNotificationAction.cs
  - src/Exceptionless.Core/Pipeline/075_CheckRateNotificationsAction.cs
  - src/Exceptionless.Core/Jobs/EventNotificationsJob.cs
  - src/Exceptionless.Core/Jobs/DailySummaryJob.cs
  - src/Exceptionless.Core/Jobs/WebHooksJob.cs
  - src/Exceptionless.Core/Models/Stack.cs
  - src/Exceptionless.Core/Models/User.cs
  - src/Exceptionless.Core/Extensions/ProjectExtensions.cs
  - src/Exceptionless.Core/Services/SlackService.cs
  - src/Exceptionless.Web/Api/Handlers/ProjectHandler.cs
  - Exceptionless.Net:src/Exceptionless/EventBuilder.cs
  - Exceptionless.JavaScript:packages/core/src/EventBuilder.ts
---

# Notifications

Exceptionless can email you, or post to a Slack channel, when something happens in a project that needs attention: a new
error, a critical error, or a regression. It can also email you a summary of each project's errors once a day.

Notification settings are per user and per project. Each person in the organization chooses what they get.

## Which events notify

| Notification              | Sent when                                                                                  | Availability                 |
| ------------------------- | ------------------------------------------------------------------------------------------ | ---------------------------- |
| **New Errors**            | An error happens that starts a new stack.                                                  | Paid plans and active trials |
| **Critical Errors**       | An error marked critical happens.                                                          | Paid plans and active trials |
| **Error Regressions**     | An event happens in a stack marked fixed, so the stack [regresses](/docs/versioning/).     | Paid plans and active trials |
| **New Events**            | An event of any type starts a new stack, such as a new log message, 404, or feature usage. | Paid plans and active trials |
| **Critical Events**       | An event of any type marked critical happens.                                              | Paid plans and active trials |
| **Daily Project Summary** | Once a day, by email only.                                                                 | All plans                    |

An event is critical when its stack has **Future Occurrences Are Critical** turned on (see
[Stacks](/docs/managing-stacks/)), or when your code marks it with `MarkAsCritical()` in .NET or `markAsCritical()` in
JavaScript.

To keep notifications useful when something breaks badly, Exceptionless limits them:

- After a stack's first two occurrences, that stack sends at most one notification every 15 minutes.
- A project sends notifications for at most 10 events every 30 minutes.
- Regressions are always sent.
- Events from stacks that are fixed, snoozed, ignored, or discarded don't notify.
- Events from an environment whose notifications are off don't notify, and a new stack or regression is reported the
  first time it reaches an environment that does. See [Environments](/docs/environments/#notifications-by-environment).
- Events from bots don't notify. Bots are user agents that look like crawlers or match the project's
  [spam detection](/docs/project-settings/#spam-detection) list.

## Turn on email notifications

1. Open the user menu at the bottom of the sidebar (or press <kbd>U</kbd>) and click **Notifications**.
2. Make sure **Enable Email Notifications** is on. This switch turns all of your notification emails on or off.
3. Under **Project Notifications**, choose the project.
4. Turn on **Daily Project Summary** and the **Event Notifications** you want. Changes save right away.

![Project Notifications settings with the daily summary and event notification switches](/assets/img/docs/notifications-project-settings-light.webp)

You can also click **Notifications** on a project's **General** settings tab to open this page with that project
selected.

Some things to know:

- You must verify your email address first. Until you do, the page shows **Email notifications are currently disabled**
  with a link to resend the verification email.
- When you create a project, your **Daily Project Summary**, **New Errors**, **Critical Errors**, and **Error
  Regressions** notifications start on. Other members of the organization start with nothing turned on for it.
- On the Free plan, the **Event Notifications** switches are disabled, with an **Upgrade now** link.

## Get an email when a project gets busy {#rate-notifications}

A rate notification emails you when a project receives many events in a short time, such as 100 errors in 5 minutes. Use
it to find out about a sudden problem even when the errors come from stacks you already know about.

1. Open **Notifications** and choose the project.
2. Under **Rate Notifications**, click **Add Rate Notification**.
3. Choose what to count (**Errors** or **All events**), the **Threshold**, and how short the time is: 5, 15, or 30
   minutes.
4. Choose how long to wait before the next email: 1 hour, 4 hours, or 1 day. Then click **Save**.

You can have up to 10 rate notifications for each project. They need a paid plan or an active trial. Bots, environments
whose notifications are off, and stacks that are fixed, snoozed, ignored, or discarded don't count, the same as for
other notifications. Events that a plan limit blocks don't count either. The count can include events from up to a
minute before the time you chose.

Rate notifications are separate from the limit of 10 events every 30 minutes, so you still get them when many errors
happen at once. They go to email only, not to Slack.

## Stop notifications for one stack {#stop-notifications-for-one-stack}

To quiet a noisy error without turning off notifications for the whole project, change that stack's status in
[Stacks](/docs/managing-stacks/#stack-statuses). A stack that's fixed, snoozed, ignored, or discarded sends no
notifications:

- **Snoozed** is the best choice for something temporary. Pick 6 hours, 1 day, 1 week, or 1 month, and the stack goes
  back to **Open**, and notifies again, when the time is up.
- **Ignored** keeps recording events, counts them against your plan, and never notifies.
- **Discarded** drops new events for the stack, so they don't count against your plan.

If the stack keeps sending critical notifications, also turn off **Future Occurrences Are Critical** in **Stack
options**. See [Mark future occurrences critical](/docs/managing-stacks/#mark-future-occurrences-critical).

## Daily project summary

The daily summary is an email for one project that covers the 24 hours ending at 01:00 UTC:

- the number of errors, how many unique stacks they came from, and how many were new,
- the most frequent error stacks and the newest ones,
- errors in stacks you've marked fixed,
- events that were blocked by a plan limit or rejected for being too big.

It's sent once a day, after the day it covers ends, to everyone who turned on **Daily Project Summary** for the project.
Projects with no errors that day still get a summary.

## Send notifications to Slack

Slack notifications post to one Slack channel per project:

1. Open the project's settings and click the **Integrations** tab.
2. Click **Connect Slack**, sign in to your Slack workspace, and choose the channel.
3. Back on the **Integrations** tab, use the switches to choose which notifications go to Slack: **New Errors**,
   **Critical Errors**, **Error Regressions**, **New Events**, and **Critical Events**.

New connections start with **New Errors**, **Critical Errors**, and **Error Regressions** on. Slack notifications follow
the same rules and limits as email, need a paid plan or an active trial, and there's no daily summary in Slack. To stop
them, click **Remove Slack**.

If Slack keeps rejecting messages, for example because the Exceptionless app was removed from the workspace,
Exceptionless disconnects Slack from the project. Connect it again to resume.

For webhooks and Zapier, see [Integrations](/docs/integrations/).

## Self-hosting

A self-hosted instance needs email settings to send notifications and daily summaries, and a Slack app to show **Connect
Slack**. See [Self-hosting configuration](/docs/self-hosting/configuration/).

## Ask Exie

[Exie](/docs/ai/exie/) is on Medium plans and up, and during a free trial once you verify your email.

```prompt exie
Which new errors appeared in this project in the last 24 hours?
```

```prompt exie
Mark this stack critical so its future occurrences send critical notifications.
```

```prompt exie
Which stacks regressed this week?
```
