import { RateNotificationEvents } from '#generated/api.ts';

import type { RateNotification } from './models';

export const MAX_RATE_NOTIFICATIONS = 10;

export const rateNotificationEventsOptions = [
    { label: 'Errors', value: RateNotificationEvents.Errors },
    { label: 'All events', value: RateNotificationEvents.All }
];

export const windowMinutesOptions = [5, 15, 30].map(toDurationOption);
export const cooldownMinutesOptions = [60, 240, 1440].map(toDurationOption);

export const defaultRateNotification: RateNotification = {
    cooldown_minutes: 60,
    events: RateNotificationEvents.Errors,
    threshold: 100,
    window_minutes: 5
};

/** Adds the rule, or replaces the one being edited. A rule that counts the same thing is replaced instead of listed twice. */
export function addOrReplaceRateNotification(rules: RateNotification[], rule: RateNotification, editing?: RateNotification): RateNotification[] {
    const index = editing ? rules.findIndex((other) => countsTheSame(other, editing)) : -1;
    const updated = index < 0 ? [...rules, rule] : rules.with(index, rule);
    return updated.filter((other) => other === rule || !countsTheSame(other, rule));
}

/** Describes when the rule sends an email, such as "100 errors in 5 minutes". */
export function describeRateNotification(rule: RateNotification): string {
    const noun = rule.events === RateNotificationEvents.Errors ? 'error' : 'event';
    return `${rule.threshold.toLocaleString('en-US')} ${noun}${rule.threshold === 1 ? '' : 's'} in ${formatMinutes(rule.window_minutes)}`;
}

/** Formats minutes in the largest whole unit, such as "5 minutes", "1 hour", or "1 day". */
export function formatMinutes(minutes: number): string {
    const [value, unit] = minutes % 1440 === 0 ? [minutes / 1440, 'day'] : minutes % 60 === 0 ? [minutes / 60, 'hour'] : [minutes, 'minute'];
    return new Intl.NumberFormat('en-US', { style: 'unit', unit, unitDisplay: 'long' }).format(value);
}

function countsTheSame(a: RateNotification, b: RateNotification): boolean {
    return a.events === b.events && a.threshold === b.threshold && a.window_minutes === b.window_minutes;
}

function toDurationOption(minutes: number) {
    return { label: formatMinutes(minutes), value: minutes };
}
