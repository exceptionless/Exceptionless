import { custom, type infer as Infer, int32, object, string } from 'zod';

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

/** An empty limit is null. The organization's limit always applies. */
export const ProjectEventLimitSchema = object({
    max_events_per_month: int32('Enter a whole number of events.').min(1, 'Enter at least 1 event.').nullable(),
    max_events_percent: int32('Enter a whole percentage.').min(1, 'Enter a percentage from 1 to 100.').max(100, 'Enter a percentage from 1 to 100.').nullable()
});
export type ProjectEventLimitFormData = Infer<typeof ProjectEventLimitSchema>;

export const UpdateProjectSchema = GeneratedUpdateProjectSchema.partial();
export type UpdateProjectFormData = Infer<typeof UpdateProjectSchema>;

export const SourceMapUploadSchema = object({
    file: custom<File | null>((value) => typeof File !== 'undefined' && value instanceof File, 'Source map file is required'),
    generated_file_url: string().url('Enter the absolute URL of the generated JavaScript file')
});
export type SourceMapUploadFormData = Infer<typeof SourceMapUploadSchema>;
