import type { UpdateOrganization as GeneratedUpdateOrganization } from '#generated/api.ts';

export type { Invoice, InvoiceGridModel, NewOrganization, OrganizationBudgetAlertSettings, ViewOrganization } from '#generated/api.ts';

// TODO: This should be generated from the backend enum - investigate why it wasn't included in the generated API
export enum SuspensionCode {
    Billing = 0,
    Overage = 1,
    Abuse = 2,
    PlanLimit = 3,
    Other = 100
}

export type UpdateOrganization = Partial<GeneratedUpdateOrganization>;
