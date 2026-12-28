import { custom, type infer as Infer, object, string, enum as zodEnum } from 'zod';

import {
    UpdateProjectSchema as GeneratedUpdateProjectSchema,
    type NewProjectEnvironmentFormData,
    NewProjectEnvironmentSchema,
    type NewProjectFormData,
    NewProjectSchema,
    type NotificationSettingsFormData,
    NotificationSettingsSchema
} from '#generated/schemas.ts';

export {
    type NewProjectEnvironmentFormData,
    NewProjectEnvironmentSchema,
    type NewProjectFormData,
    NewProjectSchema,
    type NotificationSettingsFormData,
    NotificationSettingsSchema
};

export const ClientConfigurationSettingSchema = object({
    key: string().min(1, 'Key is required'),
    value: string().min(1, 'Value is required')
});
export type ClientConfigurationSettingFormData = Infer<typeof ClientConfigurationSettingSchema>;

/** Project creation from the UI: whitespace-only names are rejected before the request. */
export const AddProjectSchema = NewProjectSchema.extend({
    name: string().trim().min(1, 'Give your app a name').max(100, 'Name must be at most 100 characters')
});

export const UpdateProjectSchema = GeneratedUpdateProjectSchema.partial();
export type UpdateProjectFormData = Infer<typeof UpdateProjectSchema>;

export const ProjectEventLimitSchema = object({
    type: zodEnum(['none', 'fixed', 'percent']),
    value: string()
}).superRefine(({ type, value }, context) => {
    const limit = value.trim() ? Number(value) : NaN;
    if (type === 'fixed' && !(Number.isInteger(limit) && limit >= 1 && limit <= 2_147_483_647)) {
        context.addIssue({ code: 'custom', message: 'Enter a whole number of at least 1.', path: ['value'] });
    } else if (type === 'percent' && !(limit > 0 && limit <= 100)) {
        context.addIssue({ code: 'custom', message: 'Enter a percentage above 0 and up to 100.', path: ['value'] });
    }
});
export type ProjectEventLimitFormData = Infer<typeof ProjectEventLimitSchema>;

export const SourceMapUploadSchema = object({
    file: custom<File | null>((value) => typeof File !== 'undefined' && value instanceof File, 'Source map file is required'),
    generated_file_url: string().url('Enter the absolute URL of the generated JavaScript file')
});
export type SourceMapUploadFormData = Infer<typeof SourceMapUploadSchema>;
