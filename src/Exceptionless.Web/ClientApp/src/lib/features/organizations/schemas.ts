import { date, type infer as Infer, number, object, string, enum as zodEnum } from 'zod';

import { SuspensionCode } from './models';

export { type NewOrganizationFormData, NewOrganizationSchema } from '#generated/schemas.ts';

export const SetBonusOrganizationSchema = object({
    bonusEvents: number().int('Bonus events must be a whole number'),
    expires: date().optional()
});
export type SetBonusOrganizationFormData = Infer<typeof SetBonusOrganizationSchema>;

export const OrganizationBillingInformationSchema = object({
    billing_address: string().max(1000, 'Billing address must be 1,000 characters or fewer.'),
    billing_name: string().max(200, 'Billing name must be 200 characters or fewer.'),
    billing_vat_id: string().max(50, 'VAT ID must be 50 characters or fewer.'),
    billing_vat_number: string().max(50, 'VAT number must be 50 characters or fewer.')
});
export type OrganizationBillingInformationFormData = Infer<typeof OrganizationBillingInformationSchema>;

export const SuspendOrganizationSchema = object({
    code: zodEnum(SuspensionCode, { message: 'Suspension code is required' }),
    notes: string().optional()
});
export type SuspendOrganizationFormData = Infer<typeof SuspendOrganizationSchema>;
