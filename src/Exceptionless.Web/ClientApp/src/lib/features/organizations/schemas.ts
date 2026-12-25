import { boolean, date, type infer as Infer, number, object, string, enum as zodEnum } from 'zod';

import { SuspensionCode } from './models';

export { type NewOrganizationFormData, NewOrganizationSchema } from '#generated/schemas.ts';

export const BudgetAlertSchema = object({
    enabled: boolean(),
    thresholds: string()
        .refine(
            (value) => parseBudgetAlertThresholds(value).every((threshold) => Number.isInteger(threshold) && threshold >= 1 && threshold <= 99),
            'Use whole-number percentages from 1 to 99.'
        )
        .refine((value) => parseBudgetAlertThresholds(value).length <= 5, 'Enter no more than five thresholds.')
}).refine(({ enabled, thresholds }) => !enabled || parseBudgetAlertThresholds(thresholds).length > 0, {
    message: 'Enter at least one threshold.',
    path: ['thresholds']
});
export type BudgetAlertFormData = Infer<typeof BudgetAlertSchema>;

/** Reads a comma-separated list such as "80, 50" as sorted, unique numbers. Text that is not a number becomes NaN. */
export function parseBudgetAlertThresholds(value: string): number[] {
    const thresholds = value
        .split(',')
        .map((threshold) => threshold.trim())
        .filter(Boolean)
        .map(Number);
    return [...new Set(thresholds)].sort((left, right) => left - right);
}

export const SetBonusOrganizationSchema = object({
    bonusEvents: number().int('Bonus events must be a whole number'),
    expires: date().optional()
});
export type SetBonusOrganizationFormData = Infer<typeof SetBonusOrganizationSchema>;

export const SuspendOrganizationSchema = object({
    code: zodEnum(SuspensionCode, { message: 'Suspension code is required' }),
    notes: string().optional()
});
export type SuspendOrganizationFormData = Infer<typeof SuspendOrganizationSchema>;
