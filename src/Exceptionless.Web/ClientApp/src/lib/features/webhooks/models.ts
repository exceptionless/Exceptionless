import type { NewWebHook as NewWebhookBase, WebHook as WebhookBase } from '#generated/api.ts';

export type { WebHookTestResult as WebhookTestResult } from '#generated/api.ts';

export interface NewWebhook extends NewWebhookBase {
    event_types: WebhookKnownEventTypes[];
}

export interface Webhook extends WebhookBase {
    event_types: WebhookKnownEventTypes[];
}

export type WebhookKnownEventTypes = 'CriticalError' | 'CriticalEvent' | 'NewError' | 'NewEvent' | 'StackPromoted' | 'StackRegression';
