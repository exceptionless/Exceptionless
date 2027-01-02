import type { infer as Infer } from "zod";

import {
  array,
  boolean,
  email,
  int,
  int32,
  iso,
  lazy,
  literal,
  number,
  object,
  record,
  string,
  union,
  unknown,
  url,
  enum as zodEnum,
} from "zod";

export const StackStatusSchema = zodEnum([
  "open",
  "fixed",
  "regressed",
  "snoozed",
  "ignored",
  "discarded",
]);
export const BulkOperationSelectionKindSchema = zodEnum(["Ids", "Filter"]);
export const BillingStatusSchema = union([
  literal(0),
  literal(1),
  literal(2),
  literal(3),
  literal(4),
]);
export const BackgroundTaskStatusSchema = zodEnum([
  "Queued",
  "Running",
  "Completed",
  "Failed",
  "Cancelled",
]);

export const AdminAssistantOrganizationUsageSchema = object({
  organization_id: string().min(1, "Organization id is required"),
  organization_name: string().min(1, "Organization name is required"),
  plan_id: string().min(1, "Plan id is required"),
  last_used_utc: iso.datetime(),
  turns: int(),
  completed: int(),
  failed: int(),
  cancelled: int(),
  provider_requests: int(),
  tool_calls: int(),
  prompt_tokens: int(),
  completion_tokens: int(),
  cost_usd: number(),
  blocked_by_concurrency: int(),
  blocked_by_rate_limit: int(),
  blocked_by_token_limit: int(),
  blocked_by_cost_limit: int(),
  monthly_token_limit: int().nullable(),
  monthly_cost_limit_usd: number().nullable(),
  token_utilization: number().nullable(),
  cost_utilization: number().nullable(),
});
export type AdminAssistantOrganizationUsageFormData = Infer<
  typeof AdminAssistantOrganizationUsageSchema
>;

export const AdminAssistantUsageResponseSchema = object({
  month: iso.datetime(),
  active_organizations: int(),
  turns: int(),
  prompt_tokens: int(),
  completion_tokens: int(),
  cost_usd: number(),
  organizations: array(lazy(() => AdminAssistantOrganizationUsageSchema)),
});
export type AdminAssistantUsageResponseFormData = Infer<
  typeof AdminAssistantUsageResponseSchema
>;

export const AssistantAccessResponseSchema = object({
  enabled: boolean(),
  has_access: boolean(),
  upgrade_required: boolean(),
  message: string().min(1, "Message is required").nullable().optional(),
  minimum_plan_id: string()
    .min(1, "Minimum plan id is required")
    .nullable()
    .optional(),
  email_verification_required: boolean(),
});
export type AssistantAccessResponseFormData = Infer<
  typeof AssistantAccessResponseSchema
>;

export const AssistantChatMessageSchema = object({
  role: string().min(1, "Role is required"),
  content: string().min(1, "Content is required"),
  is_suggested_action: boolean().nullable().optional(),
  suggested_action_label: string()
    .min(1, "Suggested action label is required")
    .nullable()
    .optional(),
  suggested_action_path: string()
    .min(1, "Suggested action path is required")
    .nullable()
    .optional(),
});
export type AssistantChatMessageFormData = Infer<
  typeof AssistantChatMessageSchema
>;

export const AssistantChatRequestSchema = object({
  messages: array(lazy(() => AssistantChatMessageSchema)),
  organization_id: string()
    .min(1, "Organization id is required")
    .nullable()
    .optional(),
  project_id: string().min(1, "Project id is required").nullable().optional(),
  path: string().min(1, "Path is required").nullable().optional(),
  conversation_id: string()
    .min(1, "Conversation id is required")
    .nullable()
    .optional(),
  time_zone: string().min(1, "Time zone is required").nullable().optional(),
});
export type AssistantChatRequestFormData = Infer<
  typeof AssistantChatRequestSchema
>;

export const AssistantConversationSharingSettingsSchema = object({
  enabled: boolean(),
  default_enabled: boolean(),
  is_overridden: boolean(),
});
export type AssistantConversationSharingSettingsFormData = Infer<
  typeof AssistantConversationSharingSettingsSchema
>;

export const AssistantModelSettingsSchema = object({
  model: string().min(1, "Model is required"),
  configured_model: string().min(1, "Configured model is required"),
  is_overridden: boolean(),
  enabled: boolean(),
  configured_enabled: boolean(),
  is_enabled_overridden: boolean(),
  is_configured: boolean(),
  conversation_sharing_default_enabled: boolean(),
});
export type AssistantModelSettingsFormData = Infer<
  typeof AssistantModelSettingsSchema
>;

export const BillingPlanSchema = object({
  id: string().min(1, "Id is required"),
  name: string().min(1, "Name is required"),
  description: string().min(1, "Description is required"),
  price: number(),
  max_projects: int32(),
  max_users: int32(),
  retention_days: int32(),
  max_events_per_month: int32(),
  has_premium_features: boolean(),
  is_hidden: boolean(),
  has_assistant: boolean(),
});
export type BillingPlanFormData = Infer<typeof BillingPlanSchema>;

export const ChangePasswordModelSchema = object({
  current_password: string()
    .min(6, "Current password must be at least 6 characters")
    .max(100, "Current password must be at most 100 characters"),
  password: string()
    .min(6, "Password must be at least 6 characters")
    .max(100, "Password must be at most 100 characters"),
});
export type ChangePasswordModelFormData = Infer<
  typeof ChangePasswordModelSchema
>;

export const ChangePlanRequestSchema = object({
  plan_id: string().min(1, "Plan id is required"),
  stripe_token: string()
    .min(1, "Stripe token is required")
    .nullable()
    .optional(),
  last4: string().min(1, '"last4" is required').nullable().optional(),
  coupon_id: string().min(1, "Coupon id is required").nullable().optional(),
});
export type ChangePlanRequestFormData = Infer<typeof ChangePlanRequestSchema>;

export const ChangePlanResultSchema = object({
  success: boolean(),
  message: string().min(1, "Message is required").nullable().optional(),
});
export type ChangePlanResultFormData = Infer<typeof ChangePlanResultSchema>;

export const ClientConfigurationSchema = object({
  version: int32(),
  settings: record(string(), string()),
});
export type ClientConfigurationFormData = Infer<
  typeof ClientConfigurationSchema
>;

export const CountResultSchema = object({
  total: int(),
  aggregations: record(
    string(),
    lazy(() => IAggregateSchema),
  ),
  data: record(string(), unknown()).nullable(),
});
export type CountResultFormData = Infer<typeof CountResultSchema>;

export const DiscardedEnvironmentSchema = object({
  key: string().min(1, "Key is required").nullable().optional(),
  name: string().min(1, "Name is required").nullable().optional(),
  count: int(),
  last_seen_utc: iso.datetime(),
});
export type DiscardedEnvironmentFormData = Infer<
  typeof DiscardedEnvironmentSchema
>;

export const DuplicateStackGroupSchema = object({
  project_id: string().min(1, "Project id is required"),
  project_name: string()
    .min(1, "Project name is required")
    .nullable()
    .optional(),
  stack: lazy(() => RelatedStackSchema),
  duplicates: array(lazy(() => SimilarStackSchema)),
});
export type DuplicateStackGroupFormData = Infer<
  typeof DuplicateStackGroupSchema
>;

export const EventSubmissionSettingsSchema = object({
  enabled: boolean(),
  configured_enabled: boolean(),
  is_overridden: boolean(),
});
export type EventSubmissionSettingsFormData = Infer<
  typeof EventSubmissionSettingsSchema
>;

export const ExternalAuthInfoSchema = object({
  clientId: string().min(1, "Client id is required"),
  code: string().min(1, "Code is required"),
  redirectUri: url(),
  inviteToken: string()
    .min(1, "Invite token is required")
    .nullable()
    .optional(),
});
export type ExternalAuthInfoFormData = Infer<typeof ExternalAuthInfoSchema>;

export const HttpValidationProblemDetailsSchema = object({
  type: string().min(1, "Type is required").nullable().optional(),
  title: string().min(1, "Title is required").nullable().optional(),
  status: int32().nullable().optional(),
  detail: string().min(1, "Detail is required").nullable().optional(),
  instance: string().min(1, "Instance is required").nullable().optional(),
  errors: record(string(), array(string())),
});
export type HttpValidationProblemDetailsFormData = Infer<
  typeof HttpValidationProblemDetailsSchema
>;

export const IAggregateSchema = object({
  data: record(string(), unknown()).optional(),
});
export type IAggregateFormData = Infer<typeof IAggregateSchema>;

export const InviteSchema = object({
  token: string().min(1, "Token is required"),
  email_address: email(),
  date_added: iso.datetime(),
});
export type InviteFormData = Infer<typeof InviteSchema>;

export const InvoiceSchema = object({
  id: string().min(1, "Id is required"),
  organization_id: string()
    .length(24, "Organization id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Organization id has invalid format"),
  organization_name: string().min(1, "Organization name is required"),
  date: iso.datetime(),
  paid: boolean(),
  status: string().min(1, "Status is required"),
  total: number(),
  items: array(lazy(() => InvoiceLineItemSchema)),
});
export type InvoiceFormData = Infer<typeof InvoiceSchema>;

export const InvoiceGridModelSchema = object({
  id: string().min(1, "Id is required"),
  date: iso.datetime(),
  paid: boolean(),
  status: string().min(1, "Status is required"),
  total: number(),
});
export type InvoiceGridModelFormData = Infer<typeof InvoiceGridModelSchema>;

export const InvoiceLineItemSchema = object({
  description: string().min(1, "Description is required"),
  date: iso.datetime().nullable().optional(),
  amount: number(),
});
export type InvoiceLineItemFormData = Infer<typeof InvoiceLineItemSchema>;

export const LoginSchema = object({
  email: email(),
  password: string()
    .min(6, "Password must be at least 6 characters")
    .max(100, "Password must be at most 100 characters"),
  invite_token: string()
    .length(40, "Invite token must be exactly 40 characters")
    .nullable()
    .optional(),
});
export type LoginFormData = Infer<typeof LoginSchema>;

export const MergedStackSchema = object({
  merged_utc: iso.datetime().nullable().optional(),
  id: string().min(1, "Id is required"),
  type: string().min(1, "Type is required"),
  title: string().min(1, "Title is required"),
  status: StackStatusSchema,
  total_occurrences: int(),
  first_occurrence: iso.datetime(),
  last_occurrence: iso.datetime(),
});
export type MergedStackFormData = Infer<typeof MergedStackSchema>;

export const MergeStacksRequestSchema = object({
  stack_ids: array(string()),
  message_pattern: string()
    .min(1, "Message pattern is required")
    .max(500, "Message pattern must be at most 500 characters")
    .nullable()
    .optional(),
});
export type MergeStacksRequestFormData = Infer<typeof MergeStacksRequestSchema>;

export const NewBulkOperationSchema = object({
  type: string()
    .min(1, "Type is required")
    .max(100, "Type must be at most 100 characters"),
  organization_id: string()
    .length(24, "Organization id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Organization id has invalid format"),
  project_id: string()
    .length(24, "Project id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Project id has invalid format")
    .nullable()
    .optional(),
  selection: lazy(() => NewBulkOperationSelectionSchema),
  parameters: record(string(), string()).nullable().optional(),
});
export type NewBulkOperationFormData = Infer<typeof NewBulkOperationSchema>;

export const NewBulkOperationSelectionSchema = object({
  kind: BulkOperationSelectionKindSchema,
  ids: array(string()).nullable().optional(),
  filter: string()
    .min(1, "Filter is required")
    .max(2000, "Filter must be at most 2000 characters")
    .nullable()
    .optional(),
  time: string()
    .min(1, "Time is required")
    .max(100, "Time must be at most 100 characters")
    .nullable()
    .optional(),
  offset: string()
    .min(1, "Offset is required")
    .max(20, "Offset must be at most 20 characters")
    .nullable()
    .optional(),
});
export type NewBulkOperationSelectionFormData = Infer<
  typeof NewBulkOperationSelectionSchema
>;

export const NewOrganizationSchema = object({
  name: string().min(1, "Name is required"),
});
export type NewOrganizationFormData = Infer<typeof NewOrganizationSchema>;

export const NewProjectSchema = object({
  organization_id: string()
    .length(24, "Organization id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Organization id has invalid format"),
  name: string().min(1, "Name is required"),
  delete_bot_data_enabled: boolean(),
  promoted_tabs: array(string()).nullable().optional(),
});
export type NewProjectFormData = Infer<typeof NewProjectSchema>;

export const NewProjectEnvironmentSchema = object({
  name: string().min(1, "Name is required"),
  notify: boolean(),
});
export type NewProjectEnvironmentFormData = Infer<
  typeof NewProjectEnvironmentSchema
>;

export const NewSavedViewSchema = object({
  organization_id: string()
    .length(24, "Organization id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Organization id has invalid format"),
  name: string()
    .min(1, "Name is required")
    .max(100, "Name must be at most 100 characters"),
  filter: string()
    .min(1, "Filter is required")
    .max(2000, "Filter must be at most 2000 characters")
    .nullable()
    .optional(),
  time: string()
    .min(1, "Time is required")
    .max(100, "Time must be at most 100 characters")
    .nullable()
    .optional(),
  sort: string()
    .min(1, "Sort is required")
    .max(100, "Sort must be at most 100 characters")
    .nullable()
    .optional(),
  slug: string()
    .min(1, "Slug is required")
    .max(100, "Slug must be at most 100 characters")
    .regex(
      /^(?![a-f0-9]{24}$)[a-z0-9]+(?:-[a-z0-9]+)*$/,
      "Slug has invalid format",
    )
    .nullable()
    .optional(),
  view_type: string().min(1, "View type is required"),
  filter_definitions: string()
    .min(1, "Filter definitions is required")
    .max(100000, "Filter definitions must be at most 100000 characters")
    .nullable()
    .optional(),
  columns: record(
    string(),
    lazy(() => SavedViewColumnSettingsSchema),
  )
    .nullable()
    .optional(),
  show_stats: boolean().nullable().optional(),
  show_chart: boolean().nullable().optional(),
  is_private: boolean().nullable().optional(),
});
export type NewSavedViewFormData = Infer<typeof NewSavedViewSchema>;

export const NewTokenSchema = object({
  organization_id: string()
    .length(24, "Organization id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Organization id has invalid format"),
  project_id: string()
    .length(24, "Project id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Project id has invalid format"),
  default_project_id: string()
    .length(24, "Default project id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Default project id has invalid format")
    .nullable()
    .optional(),
  scopes: array(string()),
  expires_utc: iso.datetime().nullable().optional(),
  notes: string().min(1, "Notes is required").nullable().optional(),
});
export type NewTokenFormData = Infer<typeof NewTokenSchema>;

export const NewWebHookSchema = object({
  organization_id: string()
    .length(24, "Organization id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Organization id has invalid format"),
  project_id: string()
    .length(24, "Project id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Project id has invalid format"),
  url: url(),
  event_types: array(
    zodEnum([
      "CriticalError",
      "CriticalEvent",
      "NewError",
      "NewEvent",
      "StackPromoted",
      "StackRegression",
    ]),
  ),
  version: string()
    .regex(/^\d+(\.\d+){1,3}$/, "Version has invalid format")
    .nullable()
    .optional(),
});
export type NewWebHookFormData = Infer<typeof NewWebHookSchema>;

export const NotDuplicateStacksRequestSchema = object({
  stack_ids: array(string()),
});
export type NotDuplicateStacksRequestFormData = Infer<
  typeof NotDuplicateStacksRequestSchema
>;

export const NotificationSettingsSchema = object({
  send_daily_summary: boolean(),
  report_new_errors: boolean(),
  report_critical_errors: boolean(),
  report_event_regressions: boolean(),
  report_new_events: boolean(),
  report_critical_events: boolean(),
});
export type NotificationSettingsFormData = Infer<
  typeof NotificationSettingsSchema
>;

export const OAuthAccountSchema = object({
  provider: string().min(1, "Provider is required"),
  provider_user_id: string().min(1, "Provider user id is required"),
  username: string().min(1, "Username is required"),
  extra_data: record(string(), string()),
});
export type OAuthAccountFormData = Infer<typeof OAuthAccountSchema>;

export const OAuthAuthorizationServerMetadataSchema = object({
  issuer: string().min(1, "Issuer is required"),
  authorization_endpoint: string().min(1, "Authorization endpoint is required"),
  token_endpoint: string().min(1, "Token endpoint is required"),
  registration_endpoint: string().min(1, "Registration endpoint is required"),
  revocation_endpoint: string().min(1, "Revocation endpoint is required"),
  grant_types_supported: array(string()),
  response_types_supported: array(string()),
  code_challenge_methods_supported: array(string()),
  token_endpoint_auth_methods_supported: array(string()),
  scopes_supported: array(string()),
  resource_documentation: string().min(1, "Resource documentation is required"),
  client_id_metadata_document_supported: boolean(),
  authorization_response_iss_parameter_supported: boolean(),
});
export type OAuthAuthorizationServerMetadataFormData = Infer<
  typeof OAuthAuthorizationServerMetadataSchema
>;

export const OAuthAuthorizeConsentResponseSchema = object({
  client_id: string().min(1, "Client id is required"),
  client_name: string().min(1, "Client name is required"),
  redirect_uri: string().min(1, "Redirect uri is required"),
  resource: string().min(1, "Resource is required"),
  scopes: array(string()),
  required_scopes: array(string()),
});
export type OAuthAuthorizeConsentResponseFormData = Infer<
  typeof OAuthAuthorizeConsentResponseSchema
>;

export const OAuthAuthorizeFormSchema = object({
  client_id: string().min(1, "Client id is required"),
  response_type: string().min(1, "Response type is required"),
  redirect_uri: string().min(1, "Redirect uri is required"),
  scope: string().min(1, "Scope is required").nullable().optional(),
  state: string().min(1, "State is required").nullable().optional(),
  code_challenge: string().min(1, "Code challenge is required"),
  code_challenge_method: string().min(1, "Code challenge method is required"),
  resource: string().min(1, "Resource is required").nullable().optional(),
  organization_ids: array(string()).nullable().optional(),
});
export type OAuthAuthorizeFormFormData = Infer<typeof OAuthAuthorizeFormSchema>;

export const OAuthAuthorizeResponseSchema = object({
  redirect_uri: string().min(1, "Redirect uri is required"),
});
export type OAuthAuthorizeResponseFormData = Infer<
  typeof OAuthAuthorizeResponseSchema
>;

export const OAuthClientRegistrationRequestSchema = object({
  redirect_uris: array(string()).nullable().optional(),
  client_name: string().min(1, "Client name is required").nullable().optional(),
  scope: string().min(1, "Scope is required").nullable().optional(),
  grant_types: array(string()).nullable().optional(),
  response_types: array(string()).nullable().optional(),
  token_endpoint_auth_method: string()
    .min(1, "Token endpoint auth method is required")
    .nullable()
    .optional(),
});
export type OAuthClientRegistrationRequestFormData = Infer<
  typeof OAuthClientRegistrationRequestSchema
>;

export const OAuthClientRegistrationResponseSchema = object({
  client_id: string().min(1, "Client id is required"),
  client_name: string().min(1, "Client name is required"),
  redirect_uris: array(string()),
  grant_types: array(string()),
  response_types: array(string()),
  scope: string().min(1, "Scope is required"),
  token_endpoint_auth_method: string().min(
    1,
    "Token endpoint auth method is required",
  ),
  client_id_issued_at: int(),
});
export type OAuthClientRegistrationResponseFormData = Infer<
  typeof OAuthClientRegistrationResponseSchema
>;

export const OAuthErrorResponseSchema = object({
  error: string().min(1, "Error is required"),
  error_description: string()
    .min(1, "Error description is required")
    .nullable()
    .optional(),
});
export type OAuthErrorResponseFormData = Infer<typeof OAuthErrorResponseSchema>;

export const OAuthProtectedResourceMetadataSchema = object({
  resource: string().min(1, "Resource is required"),
  authorization_servers: array(string()),
  scopes_supported: array(string()),
  bearer_methods_supported: array(string()),
  resource_documentation: string().min(1, "Resource documentation is required"),
});
export type OAuthProtectedResourceMetadataFormData = Infer<
  typeof OAuthProtectedResourceMetadataSchema
>;

export const OAuthRevokeFormSchema = object({
  token: string().min(1, "Token is required").nullable().optional(),
  client_id: string().min(1, "Client id is required").nullable().optional(),
});
export type OAuthRevokeFormFormData = Infer<typeof OAuthRevokeFormSchema>;

export const OAuthTokenFormSchema = object({
  grant_type: string().min(1, "Grant type is required"),
  code: string().min(1, "Code is required").nullable().optional(),
  redirect_uri: string()
    .min(1, "Redirect uri is required")
    .nullable()
    .optional(),
  client_id: string().min(1, "Client id is required").nullable().optional(),
  code_verifier: string()
    .min(1, "Code verifier is required")
    .nullable()
    .optional(),
  refresh_token: string()
    .min(1, "Refresh token is required")
    .nullable()
    .optional(),
  resource: string().min(1, "Resource is required").nullable().optional(),
});
export type OAuthTokenFormFormData = Infer<typeof OAuthTokenFormSchema>;

export const OAuthTokenResponseSchema = object({
  access_token: string().min(1, "Access token is required"),
  token_type: string().min(1, "Token type is required"),
  expires_in: int32(),
  refresh_token: string()
    .min(1, "Refresh token is required")
    .nullable()
    .optional(),
  scope: string().min(1, "Scope is required").nullable().optional(),
  resource: string().min(1, "Resource is required").nullable().optional(),
});
export type OAuthTokenResponseFormData = Infer<typeof OAuthTokenResponseSchema>;

export const PersistentEventSchema = object({
  id: string()
    .length(24, "Id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Id has invalid format"),
  organization_id: string()
    .length(24, "Organization id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Organization id has invalid format"),
  project_id: string()
    .length(24, "Project id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Project id has invalid format"),
  stack_id: string()
    .length(24, "Stack id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Stack id has invalid format"),
  is_first_occurrence: boolean(),
  created_utc: iso.datetime(),
  idx: record(string(), unknown()).nullable().optional(),
  environment: string()
    .min(1, "Environment is required")
    .max(64, "Environment must be at most 64 characters")
    .regex(
      /^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$/,
      "Environment has invalid format",
    )
    .nullable()
    .optional(),
  type: string()
    .min(1, "Type is required")
    .max(100, "Type must be at most 100 characters")
    .nullable(),
  source: string()
    .min(1, "Source is required")
    .max(2000, "Source must be at most 2000 characters")
    .nullable()
    .optional(),
  date: iso.datetime(),
  tags: array(string()).nullable().optional(),
  message: string()
    .min(1, "Message is required")
    .max(2000, "Message must be at most 2000 characters")
    .nullable()
    .optional(),
  geo: string().min(1, "Geo is required").nullable().optional(),
  value: number().nullable().optional(),
  count: int32().nullable().optional(),
  data: record(string(), unknown()).nullable().optional(),
  reference_id: string()
    .min(1, "Reference id is required")
    .nullable()
    .optional(),
});
export type PersistentEventFormData = Infer<typeof PersistentEventSchema>;

export const PredefinedSavedViewDefinitionSchema = object({
  key: string().min(1, "Key is required"),
  name: string().min(1, "Name is required"),
  slug: string().min(1, "Slug is required"),
  viewType: string().min(1, "View type is required"),
  filter: string().min(1, "Filter is required").nullable().optional(),
  time: string().min(1, "Time is required").nullable().optional(),
  sort: string().min(1, "Sort is required").nullable().optional(),
  filterDefinitions: unknown().optional(),
  columns: record(
    string(),
    lazy(() => SavedViewColumnSettingsSchema),
  )
    .nullable()
    .optional(),
  showStats: boolean().nullable().optional(),
  showChart: boolean().nullable().optional(),
});
export type PredefinedSavedViewDefinitionFormData = Infer<
  typeof PredefinedSavedViewDefinitionSchema
>;

export const ProblemDetailsSchema = object({
  type: string().min(1, "Type is required").nullable().optional(),
  title: string().min(1, "Title is required").nullable().optional(),
  status: int32().nullable().optional(),
  detail: string().min(1, "Detail is required").nullable().optional(),
  instance: string().min(1, "Instance is required").nullable().optional(),
});
export type ProblemDetailsFormData = Infer<typeof ProblemDetailsSchema>;

export const ProjectDiscardedEnvironmentsSchema = object({
  retention_days: int32(),
  environments: array(lazy(() => DiscardedEnvironmentSchema)),
  other_events: int(),
  other_names: int32(),
  other_names_capped: boolean(),
});
export type ProjectDiscardedEnvironmentsFormData = Infer<
  typeof ProjectDiscardedEnvironmentsSchema
>;

export const ProjectEnvironmentSchema = object({
  name: string()
    .min(1, "Name is required")
    .max(64, "Name must be at most 64 characters"),
  notify: boolean(),
  created_utc: iso.datetime(),
});
export type ProjectEnvironmentFormData = Infer<typeof ProjectEnvironmentSchema>;

export const ProjectEnvironmentSettingsSchema = object({
  environments: array(lazy(() => ProjectEnvironmentSchema)),
  discard_unlisted_environments: boolean(),
  discard_events_without_environment: boolean(),
  notify_other_environments: boolean(),
});
export type ProjectEnvironmentSettingsFormData = Infer<
  typeof ProjectEnvironmentSettingsSchema
>;

export const ProjectStackingSettingsSchema = object({
  rules: string().min(1, "Rules is required").nullable().optional(),
  disabled_rules: array(string()),
  rule_sets: array(lazy(() => StackingRuleSetInfoSchema)),
  platforms: array(string()),
  assistant_duplicates_enabled: boolean(),
});
export type ProjectStackingSettingsFormData = Infer<
  typeof ProjectStackingSettingsSchema
>;

export const RecordProductTourResultSchema = object({
  recorded_utc: iso.datetime(),
});
export type RecordProductTourResultFormData = Infer<
  typeof RecordProductTourResultSchema
>;

export const RelatedStackSchema = object({
  id: string().min(1, "Id is required"),
  type: string().min(1, "Type is required"),
  title: string().min(1, "Title is required"),
  status: StackStatusSchema,
  total_occurrences: int(),
  first_occurrence: iso.datetime(),
  last_occurrence: iso.datetime(),
});
export type RelatedStackFormData = Infer<typeof RelatedStackSchema>;

export const ResetPasswordModelSchema = object({
  password_reset_token: string().length(
    40,
    "Password reset token must be exactly 40 characters",
  ),
  password: string()
    .min(6, "Password must be at least 6 characters")
    .max(100, "Password must be at most 100 characters"),
});
export type ResetPasswordModelFormData = Infer<typeof ResetPasswordModelSchema>;

export const SavedViewColumnSettingsSchema = object({
  visible: boolean().nullable().optional(),
  auto_fill: boolean().nullable().optional(),
  wrap: boolean().nullable().optional(),
  format: string().min(1, "Format is required").nullable().optional(),
  position: int32()
    .min(0, "Position must be at least 0")
    .max(49, "Position must be at most 49")
    .nullable()
    .optional(),
  width: int32()
    .min(48, "Width must be at least 48")
    .max(1200, "Width must be at most 1200")
    .nullable()
    .optional(),
});
export type SavedViewColumnSettingsFormData = Infer<
  typeof SavedViewColumnSettingsSchema
>;

export const SeparateStackRequestSchema = object({
  stack_id: string().min(1, "Stack id is required"),
});
export type SeparateStackRequestFormData = Infer<
  typeof SeparateStackRequestSchema
>;

export const SignupSchema = object({
  name: string().min(1, "Name is required"),
  email: email(),
  password: string()
    .min(6, "Password must be at least 6 characters")
    .max(100, "Password must be at most 100 characters"),
  invite_token: string()
    .length(40, "Invite token must be exactly 40 characters")
    .nullable()
    .optional(),
});
export type SignupFormData = Infer<typeof SignupSchema>;

export const SimilarStackSchema = object({
  reasons: array(string()),
  id: string().min(1, "Id is required"),
  type: string().min(1, "Type is required"),
  title: string().min(1, "Title is required"),
  status: StackStatusSchema,
  total_occurrences: int(),
  first_occurrence: iso.datetime(),
  last_occurrence: iso.datetime(),
});
export type SimilarStackFormData = Infer<typeof SimilarStackSchema>;

export const SourceMapArtifactSchema = object({
  id: string().min(1, "Id is required"),
  generated_file_url: url(),
  source_map_url: url().nullable().optional(),
  file_name: string().min(1, "File name is required").nullable().optional(),
  size: int(),
  is_auto_downloaded: boolean(),
  created_utc: iso.datetime(),
  last_used_utc: iso.datetime().nullable().optional(),
});
export type SourceMapArtifactFormData = Infer<typeof SourceMapArtifactSchema>;

export const StackSchema = object({
  id: string()
    .length(24, "Id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Id has invalid format"),
  organization_id: string()
    .length(24, "Organization id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Organization id has invalid format"),
  project_id: string()
    .length(24, "Project id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Project id has invalid format"),
  type: string()
    .min(1, "Type is required")
    .max(100, "Type must be at most 100 characters"),
  status: StackStatusSchema,
  snooze_until_utc: iso.datetime().nullable().optional(),
  signature_hash: string().min(1, "Signature hash is required"),
  signature_aliases: array(string()).nullable().optional(),
  merged_into_stack_id: string()
    .length(24, "Merged into stack id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Merged into stack id has invalid format")
    .nullable()
    .optional(),
  merged_utc: iso.datetime().nullable().optional(),
  not_duplicate_stack_ids: array(string()).nullable().optional(),
  signature_info: record(string(), string()),
  fixed_in_version: string().nullable().optional(),
  date_fixed: iso.datetime().nullable().optional(),
  title: string()
    .min(1, "Title is required")
    .max(1000, "Title must be at most 1000 characters"),
  total_occurrences: int32(),
  first_occurrence: iso.datetime(),
  last_occurrence: iso.datetime(),
  description: string().min(1, "Description is required").nullable().optional(),
  occurrences_are_critical: boolean(),
  is_new_notification_pending: boolean(),
  is_regression_notification_pending: boolean(),
  previous_stack_id: string()
    .length(24, "Previous stack id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Previous stack id has invalid format")
    .nullable()
    .optional(),
  references: array(string()),
  tags: array(string()),
  duplicate_signature: string().min(1, "Duplicate signature is required"),
  created_utc: iso.datetime(),
  updated_utc: iso.datetime(),
  is_deleted: boolean(),
  allow_notifications: boolean(),
});
export type StackFormData = Infer<typeof StackSchema>;

export const StackGroupingSchema = object({
  explanation: string().min(1, "Explanation is required"),
  merged_stacks: array(lazy(() => MergedStackSchema)),
  duplicates: array(lazy(() => SimilarStackSchema)),
  not_duplicates: array(lazy(() => RelatedStackSchema)),
  previous_stack: lazy(() => RelatedStackSchema).optional(),
});
export type StackGroupingFormData = Infer<typeof StackGroupingSchema>;

export const StackingPreviewSchema = object({
  events_sampled: int32(),
  stacks_before: int32(),
  stacks_after: int32(),
  merged_stacks: int32(),
  split_stacks: int32(),
  merges: array(array(lazy(() => StackingPreviewStackSchema))),
  splits: array(lazy(() => StackingPreviewSplitSchema)),
  rule_hits: array(lazy(() => StackingRuleHitsSchema)),
});
export type StackingPreviewFormData = Infer<typeof StackingPreviewSchema>;

export const StackingPreviewSplitSchema = object({
  stack: lazy(() => StackingPreviewStackSchema),
  new_stack_count: int32(),
});
export type StackingPreviewSplitFormData = Infer<
  typeof StackingPreviewSplitSchema
>;

export const StackingPreviewStackSchema = object({
  id: string().min(1, "Id is required"),
  title: string().min(1, "Title is required").nullable(),
});
export type StackingPreviewStackFormData = Infer<
  typeof StackingPreviewStackSchema
>;

export const StackingRuleHitsSchema = object({
  id: string().min(1, "Id is required"),
  events: int32(),
});
export type StackingRuleHitsFormData = Infer<typeof StackingRuleHitsSchema>;

export const StackingRuleInfoSchema = object({
  id: string().min(1, "Id is required"),
  text: string().min(1, "Text is required"),
  comment: string().min(1, "Comment is required").nullable().optional(),
});
export type StackingRuleInfoFormData = Infer<typeof StackingRuleInfoSchema>;

export const StackingRuleSetInfoSchema = object({
  id: string().min(1, "Id is required"),
  platform: string().min(1, "Platform is required"),
  name: string().min(1, "Name is required"),
  title: string().min(1, "Title is required"),
  description: string().min(1, "Description is required").nullable().optional(),
  rules: array(lazy(() => StackingRuleInfoSchema)),
});
export type StackingRuleSetInfoFormData = Infer<
  typeof StackingRuleSetInfoSchema
>;

export const StringValueFromBodySchema = object({
  value: string().min(1, "Value is required").nullable(),
});
export type StringValueFromBodyFormData = Infer<
  typeof StringValueFromBodySchema
>;

export const TestStackingRulesSchema = object({
  rules: string().min(1, "Rules is required").nullable().optional(),
  disabled_rules: array(string()).nullable().optional(),
});
export type TestStackingRulesFormData = Infer<typeof TestStackingRulesSchema>;

export const TokenResultSchema = object({
  token: string().min(1, "Token is required"),
});
export type TokenResultFormData = Infer<typeof TokenResultSchema>;

export const TrialSettingsSchema = object({
  blocked_email_domains: array(string()),
  default_blocked_email_domains: array(string()),
  is_default: boolean(),
});
export type TrialSettingsFormData = Infer<typeof TrialSettingsSchema>;

export const UpdateAssistantConversationSharingSchema = object({
  enabled: boolean().nullable(),
});
export type UpdateAssistantConversationSharingFormData = Infer<
  typeof UpdateAssistantConversationSharingSchema
>;

export const UpdateAssistantConversationSharingSettingsSchema = object({
  enabled: boolean(),
});
export type UpdateAssistantConversationSharingSettingsFormData = Infer<
  typeof UpdateAssistantConversationSharingSettingsSchema
>;

export const UpdateAssistantEnabledSettingsSchema = object({
  enabled: boolean().nullable().optional(),
});
export type UpdateAssistantEnabledSettingsFormData = Infer<
  typeof UpdateAssistantEnabledSettingsSchema
>;

export const UpdateAssistantSettingsSchema = object({
  model: string()
    .min(1, "Model is required")
    .max(200, "Model must be at most 200 characters")
    .nullable()
    .optional(),
});
export type UpdateAssistantSettingsFormData = Infer<
  typeof UpdateAssistantSettingsSchema
>;

export const UpdateEmailAddressResultSchema = object({
  is_verified: boolean(),
});
export type UpdateEmailAddressResultFormData = Infer<
  typeof UpdateEmailAddressResultSchema
>;

export const UpdateEventSchema = object({
  email_address: email().nullable().optional(),
  description: string().min(1, "Description is required").nullable().optional(),
});
export type UpdateEventFormData = Infer<typeof UpdateEventSchema>;

export const UpdateEventSubmissionSettingsSchema = object({
  enabled: boolean().nullable().optional(),
});
export type UpdateEventSubmissionSettingsFormData = Infer<
  typeof UpdateEventSubmissionSettingsSchema
>;

export const UpdateProjectSchema = object({
  name: string().min(1, "Name is required").optional(),
  delete_bot_data_enabled: boolean().optional(),
  promoted_tabs: array(string()).nullable().optional(),
});
export type UpdateProjectFormData = Infer<typeof UpdateProjectSchema>;

export const UpdateProjectEnvironmentSchema = object({
  notify: boolean().nullable(),
});
export type UpdateProjectEnvironmentFormData = Infer<
  typeof UpdateProjectEnvironmentSchema
>;

export const UpdateProjectEnvironmentSettingsSchema = object({
  discard_unlisted_environments: boolean().nullable().optional(),
  discard_events_without_environment: boolean().nullable().optional(),
  notify_other_environments: boolean().nullable().optional(),
});
export type UpdateProjectEnvironmentSettingsFormData = Infer<
  typeof UpdateProjectEnvironmentSettingsSchema
>;

export const UpdateProjectStackingSettingsSchema = object({
  rules: string().min(1, "Rules is required").nullable().optional(),
  disabled_rules: array(string()).nullable().optional(),
  assistant_duplicates_enabled: boolean().nullable().optional(),
});
export type UpdateProjectStackingSettingsFormData = Infer<
  typeof UpdateProjectStackingSettingsSchema
>;

export const UpdateSavedViewSchema = object({
  name: string().min(1, "Name is required").nullable().optional(),
  filter: string().min(1, "Filter is required").nullable().optional(),
  time: string().min(1, "Time is required").nullable().optional(),
  sort: string().min(1, "Sort is required").nullable().optional(),
  slug: string().min(1, "Slug is required").nullable().optional(),
  filter_definitions: string()
    .min(1, "Filter definitions is required")
    .nullable()
    .optional(),
  columns: record(
    string(),
    lazy(() => SavedViewColumnSettingsSchema),
  )
    .nullable()
    .optional(),
  show_stats: boolean().nullable().optional(),
  show_chart: boolean().nullable().optional(),
});
export type UpdateSavedViewFormData = Infer<typeof UpdateSavedViewSchema>;

export const UpdateSavedViewDefaultSchema = object({
  saved_view_id: string()
    .length(24, "Saved view id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Saved view id has invalid format")
    .nullable()
    .optional(),
});
export type UpdateSavedViewDefaultFormData = Infer<
  typeof UpdateSavedViewDefaultSchema
>;

export const UpdateSavedViewOrderSchema = object({
  saved_view_ids: array(string()),
});
export type UpdateSavedViewOrderFormData = Infer<
  typeof UpdateSavedViewOrderSchema
>;

export const UpdateTokenSchema = object({
  is_disabled: boolean().optional(),
  notes: string().min(1, "Notes is required").nullable().optional(),
});
export type UpdateTokenFormData = Infer<typeof UpdateTokenSchema>;

export const UpdateTrialSettingsSchema = object({
  blocked_email_domains: array(string()).nullable().optional(),
});
export type UpdateTrialSettingsFormData = Infer<
  typeof UpdateTrialSettingsSchema
>;

export const UpdateUserSchema = object({
  full_name: string().min(1, "Full name is required").optional(),
  email_notifications_enabled: boolean().optional(),
});
export type UpdateUserFormData = Infer<typeof UpdateUserSchema>;

export const UsageHourInfoSchema = object({
  date: iso.datetime(),
  total: int32(),
  blocked: int32(),
  discarded: int32(),
  too_big: int32(),
  deleted: int32(),
});
export type UsageHourInfoFormData = Infer<typeof UsageHourInfoSchema>;

export const UsageInfoSchema = object({
  date: iso.datetime(),
  limit: int32(),
  total: int32(),
  blocked: int32(),
  discarded: int32(),
  too_big: int32(),
  deleted: int32(),
});
export type UsageInfoFormData = Infer<typeof UsageInfoSchema>;

export const UserSchema = object({
  id: string()
    .length(24, "Id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Id has invalid format"),
  organization_ids: array(string()),
  authentication_version: string().nullable().optional(),
  password: string().min(1, "Password is required").nullable().optional(),
  salt: string().min(1, "Salt is required").nullable().optional(),
  password_reset_token: string()
    .min(1, "Password reset token is required")
    .nullable()
    .optional(),
  password_reset_token_expiration: iso.datetime(),
  o_auth_accounts: array(lazy(() => OAuthAccountSchema)),
  organization_preferences: array(lazy(() => UserOrganizationPreferenceSchema)),
  saved_view_orders: array(lazy(() => UserSavedViewOrderPreferenceSchema)),
  product_tours: record(string(), unknown()),
  full_name: string().min(1, "Full name is required"),
  email_address: email(),
  avatar_file_name: string()
    .min(1, "Avatar file name is required")
    .max(2000, "Avatar file name must be at most 2000 characters")
    .nullable()
    .optional(),
  email_notifications_enabled: boolean(),
  assistant_conversation_sharing_enabled: boolean().nullable().optional(),
  is_email_address_verified: boolean(),
  verify_email_address_token: string()
    .min(1, "Verify email address token is required")
    .nullable()
    .optional(),
  verify_email_address_token_expiration: iso.datetime(),
  trial_started_utc: iso.datetime().nullable().optional(),
  is_active: boolean(),
  roles: array(string()),
  created_utc: iso.datetime(),
  updated_utc: iso.datetime(),
});
export type UserFormData = Infer<typeof UserSchema>;

export const UserDescriptionSchema = object({
  email_address: email().nullable().optional(),
  description: string().min(1, "Description is required").nullable().optional(),
  data: record(string(), unknown()).nullable().optional(),
});
export type UserDescriptionFormData = Infer<typeof UserDescriptionSchema>;

export const UserOrganizationPreferenceSchema = object({
  organization_id: string()
    .length(24, "Organization id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Organization id has invalid format"),
  default_saved_view_id: string()
    .length(24, "Default saved view id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Default saved view id has invalid format"),
});
export type UserOrganizationPreferenceFormData = Infer<
  typeof UserOrganizationPreferenceSchema
>;

export const UserSavedViewOrderPreferenceSchema = object({
  organization_id: string()
    .length(24, "Organization id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Organization id has invalid format"),
  view_type: string().min(1, "View type is required"),
  saved_view_ids: array(string()),
});
export type UserSavedViewOrderPreferenceFormData = Infer<
  typeof UserSavedViewOrderPreferenceSchema
>;

export const VerifyEmailAddressResultSchema = object({
  email_address: email(),
});
export type VerifyEmailAddressResultFormData = Infer<
  typeof VerifyEmailAddressResultSchema
>;

export const ViewBackgroundTaskSchema = object({
  id: string()
    .length(24, "Id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Id has invalid format"),
  organization_id: string()
    .length(24, "Organization id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Organization id has invalid format"),
  project_id: string()
    .length(24, "Project id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Project id has invalid format")
    .nullable()
    .optional(),
  type: string().min(1, "Type is required"),
  description: string().min(1, "Description is required"),
  status: BackgroundTaskStatusSchema,
  progress: int32(),
  total: int(),
  processed: int(),
  succeeded: int(),
  failed: int(),
  can_cancel: boolean(),
  selection: lazy(() => ViewBulkOperationSelectionSchema).optional(),
  created_by_user_id: string()
    .length(24, "Created by user id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Created by user id has invalid format"),
  created_utc: iso.datetime(),
  started_utc: iso.datetime().nullable().optional(),
  completed_utc: iso.datetime().nullable().optional(),
  updated_utc: iso.datetime(),
  message: string().min(1, "Message is required").nullable().optional(),
});
export type ViewBackgroundTaskFormData = Infer<typeof ViewBackgroundTaskSchema>;

export const ViewBulkOperationSelectionSchema = object({
  kind: BulkOperationSelectionKindSchema,
  id_count: int32().nullable().optional(),
  filter: string().min(1, "Filter is required").nullable().optional(),
  time: string().min(1, "Time is required").nullable().optional(),
  utc_start: iso.datetime().nullable().optional(),
  utc_end: iso.datetime().nullable().optional(),
});
export type ViewBulkOperationSelectionFormData = Infer<
  typeof ViewBulkOperationSelectionSchema
>;

export const ViewCurrentUserSchema = object({
  hash: string().min(1, "Hash is required").nullable().optional(),
  has_local_account: boolean(),
  o_auth_accounts: array(lazy(() => OAuthAccountSchema)),
  organization_preferences: array(lazy(() => UserOrganizationPreferenceSchema)),
  saved_view_orders: array(lazy(() => UserSavedViewOrderPreferenceSchema)),
  product_tours: record(string(), unknown()),
  id: string()
    .length(24, "Id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Id has invalid format"),
  organization_ids: array(string()),
  full_name: string().min(1, "Full name is required"),
  email_address: email(),
  avatar_url: url().nullable().optional(),
  email_notifications_enabled: boolean(),
  is_email_address_verified: boolean(),
  is_active: boolean(),
  is_invite: boolean(),
  roles: array(string()),
});
export type ViewCurrentUserFormData = Infer<typeof ViewCurrentUserSchema>;

export const ViewOAuthGrantSchema = object({
  id: string().min(1, "Id is required"),
  client_id: string().min(1, "Client id is required"),
  application_name: string().min(1, "Application name is required"),
  is_application_disabled: boolean(),
  scopes: array(string()),
  organization_ids: array(string()),
  resources: array(lazy(() => ViewOAuthGrantResourceSchema)),
  created_utc: iso.datetime(),
  updated_utc: iso.datetime(),
  expires_utc: iso.datetime().nullable().optional(),
  refresh_expires_utc: iso.datetime().nullable().optional(),
});
export type ViewOAuthGrantFormData = Infer<typeof ViewOAuthGrantSchema>;

export const ViewOAuthGrantResourceSchema = object({
  resource: string().min(1, "Resource is required"),
  scopes: array(string()),
  organization_ids: array(string()),
});
export type ViewOAuthGrantResourceFormData = Infer<
  typeof ViewOAuthGrantResourceSchema
>;

export const ViewOrganizationSchema = object({
  id: string()
    .length(24, "Id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Id has invalid format"),
  created_utc: iso.datetime(),
  updated_utc: iso.datetime(),
  name: string().min(1, "Name is required"),
  default_saved_view_id: string()
    .length(24, "Default saved view id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Default saved view id has invalid format")
    .nullable()
    .optional(),
  icon_url: url().nullable().optional(),
  plan_id: string().min(1, "Plan id is required"),
  plan_name: string().min(1, "Plan name is required"),
  plan_description: string().min(1, "Plan description is required"),
  card_last4: string().min(1, '"card last4" is required').nullable().optional(),
  subscribe_date: iso.datetime().nullable().optional(),
  billing_change_date: iso.datetime().nullable().optional(),
  billing_changed_by_user_id: string()
    .length(24, "Billing changed by user id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Billing changed by user id has invalid format")
    .nullable()
    .optional(),
  billing_status: BillingStatusSchema,
  billing_price: number(),
  trial_ends_utc: iso.datetime().nullable().optional(),
  max_events_per_month: int32(),
  bonus_events_per_month: int32(),
  bonus_expiration: iso.datetime().nullable().optional(),
  retention_days: int32(),
  is_suspended: boolean(),
  suspension_code: string()
    .min(1, "Suspension code is required")
    .nullable()
    .optional(),
  suspension_notes: string()
    .min(1, "Suspension notes is required")
    .nullable()
    .optional(),
  suspension_date: iso.datetime().nullable().optional(),
  has_premium_features: boolean(),
  features: array(string()),
  max_users: int32(),
  max_projects: int32(),
  project_count: int(),
  stack_count: int(),
  event_count: int(),
  invites: array(lazy(() => InviteSchema)),
  usage_hours: array(lazy(() => UsageHourInfoSchema)),
  usage: array(lazy(() => UsageInfoSchema)),
  data: record(string(), unknown()).nullable().optional(),
  is_throttled: boolean(),
  is_over_monthly_limit: boolean(),
  is_over_request_limit: boolean(),
});
export type ViewOrganizationFormData = Infer<typeof ViewOrganizationSchema>;

export const ViewProjectSchema = object({
  id: string()
    .length(24, "Id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Id has invalid format"),
  created_utc: iso.datetime(),
  organization_id: string()
    .length(24, "Organization id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Organization id has invalid format"),
  organization_name: string().min(1, "Organization name is required"),
  name: string().min(1, "Name is required"),
  delete_bot_data_enabled: boolean(),
  environments: array(lazy(() => ProjectEnvironmentSchema)),
  discard_unlisted_environments: boolean(),
  discard_events_without_environment: boolean(),
  notify_other_environments: boolean(),
  data: record(string(), unknown()).nullable().optional(),
  promoted_tabs: array(string()),
  is_configured: boolean().nullable().optional(),
  stack_count: int(),
  event_count: int(),
  has_premium_features: boolean(),
  has_slack_integration: boolean(),
  usage_hours: array(lazy(() => UsageHourInfoSchema)),
  usage: array(lazy(() => UsageInfoSchema)),
});
export type ViewProjectFormData = Infer<typeof ViewProjectSchema>;

export const ViewSavedViewSchema = object({
  id: string()
    .length(24, "Id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Id has invalid format"),
  organization_id: string()
    .length(24, "Organization id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Organization id has invalid format"),
  user_id: string()
    .length(24, "User id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "User id has invalid format")
    .nullable()
    .optional(),
  created_by_user_id: string()
    .length(24, "Created by user id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Created by user id has invalid format"),
  updated_by_user_id: string()
    .length(24, "Updated by user id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Updated by user id has invalid format")
    .nullable()
    .optional(),
  predefined_key: string()
    .min(1, "Predefined key is required")
    .nullable()
    .optional(),
  filter: string().min(1, "Filter is required").nullable().optional(),
  filter_definitions: string()
    .min(1, "Filter definitions is required")
    .nullable()
    .optional(),
  columns: record(
    string(),
    lazy(() => SavedViewColumnSettingsSchema),
  )
    .nullable()
    .optional(),
  show_stats: boolean().nullable().optional(),
  show_chart: boolean().nullable().optional(),
  name: string().min(1, "Name is required"),
  slug: string().min(1, "Slug is required"),
  time: string().min(1, "Time is required").nullable().optional(),
  sort: string().min(1, "Sort is required").nullable().optional(),
  version: int32(),
  view_type: string().min(1, "View type is required"),
  created_utc: iso.datetime(),
  updated_utc: iso.datetime(),
});
export type ViewSavedViewFormData = Infer<typeof ViewSavedViewSchema>;

export const ViewTokenSchema = object({
  id: string()
    .length(24, "Id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Id has invalid format"),
  organization_id: string()
    .length(24, "Organization id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Organization id has invalid format"),
  project_id: string()
    .length(24, "Project id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Project id has invalid format"),
  user_id: string()
    .length(24, "User id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "User id has invalid format")
    .nullable()
    .optional(),
  default_project_id: string()
    .length(24, "Default project id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Default project id has invalid format")
    .nullable()
    .optional(),
  scopes: array(string()),
  expires_utc: iso.datetime().nullable().optional(),
  notes: string().min(1, "Notes is required").nullable().optional(),
  is_disabled: boolean(),
  is_suspended: boolean(),
  created_utc: iso.datetime(),
  updated_utc: iso.datetime(),
});
export type ViewTokenFormData = Infer<typeof ViewTokenSchema>;

export const ViewUserSchema = object({
  id: string()
    .length(24, "Id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Id has invalid format"),
  organization_ids: array(string()),
  full_name: string().min(1, "Full name is required"),
  email_address: email(),
  avatar_url: url().nullable().optional(),
  email_notifications_enabled: boolean(),
  is_email_address_verified: boolean(),
  is_active: boolean(),
  is_invite: boolean(),
  roles: array(string()),
});
export type ViewUserFormData = Infer<typeof ViewUserSchema>;

export const WebHookSchema = object({
  id: string()
    .length(24, "Id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Id has invalid format"),
  organization_id: string()
    .length(24, "Organization id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Organization id has invalid format"),
  project_id: string()
    .length(24, "Project id must be exactly 24 characters")
    .regex(/^[a-fA-F0-9]{24}$/, "Project id has invalid format"),
  url: url(),
  event_types: array(
    zodEnum([
      "CriticalError",
      "CriticalEvent",
      "NewError",
      "NewEvent",
      "StackPromoted",
      "StackRegression",
    ]),
  ),
  is_enabled: boolean(),
  version: string(),
  created_utc: iso.datetime(),
});
export type WebHookFormData = Infer<typeof WebHookSchema>;

export const WorkInProgressResultSchema = object({
  workers: array(string()),
});
export type WorkInProgressResultFormData = Infer<
  typeof WorkInProgressResultSchema
>;
