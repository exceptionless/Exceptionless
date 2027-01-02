export enum StackStatus {
  Open = "open",
  Fixed = "fixed",
  Regressed = "regressed",
  Snoozed = "snoozed",
  Ignored = "ignored",
  Discarded = "discarded",
}

export enum BulkOperationSelectionKind {
  Ids = "Ids",
  Filter = "Filter",
}

export enum BillingStatus {
  Trialing = 0,
  Active = 1,
  PastDue = 2,
  Canceled = 3,
  Unpaid = 4,
}

export enum BackgroundTaskStatus {
  Queued = "Queued",
  Running = "Running",
  Completed = "Completed",
  Failed = "Failed",
  Cancelled = "Cancelled",
}

export interface AdminAssistantOrganizationUsage {
  organization_id: string;
  organization_name: string;
  plan_id: string;
  /** @format date-time */
  last_used_utc: string;
  /** @format int64 */
  turns: number;
  /** @format int64 */
  completed: number;
  /** @format int64 */
  failed: number;
  /** @format int64 */
  cancelled: number;
  /** @format int64 */
  provider_requests: number;
  /** @format int64 */
  tool_calls: number;
  /** @format int64 */
  prompt_tokens: number;
  /** @format int64 */
  completion_tokens: number;
  /** @format double */
  cost_usd: number;
  /** @format int64 */
  blocked_by_concurrency: number;
  /** @format int64 */
  blocked_by_rate_limit: number;
  /** @format int64 */
  blocked_by_token_limit: number;
  /** @format int64 */
  blocked_by_cost_limit: number;
  /** @format int64 */
  monthly_token_limit?: null | number;
  /** @format double */
  monthly_cost_limit_usd?: null | number;
  /** @format double */
  token_utilization?: null | number;
  /** @format double */
  cost_utilization?: null | number;
}

export interface AdminAssistantUsageResponse {
  /** @format date-time */
  month: string;
  /** @format int64 */
  active_organizations: number;
  /** @format int64 */
  turns: number;
  /** @format int64 */
  prompt_tokens: number;
  /** @format int64 */
  completion_tokens: number;
  /** @format double */
  cost_usd: number;
  organizations: AdminAssistantOrganizationUsage[];
}

export interface AssistantAccessResponse {
  enabled: boolean;
  has_access: boolean;
  upgrade_required: boolean;
  message?: null | string;
  minimum_plan_id?: null | string;
  email_verification_required: boolean;
}

export interface AssistantChatMessage {
  role: string;
  content: string;
  is_suggested_action?: null | boolean;
  suggested_action_label?: null | string;
  suggested_action_path?: null | string;
}

export interface AssistantChatRequest {
  messages: AssistantChatMessage[];
  organization_id?: null | string;
  project_id?: null | string;
  path?: null | string;
  conversation_id?: null | string;
  time_zone?: null | string;
}

export interface AssistantConversationSharingSettings {
  enabled: boolean;
  default_enabled: boolean;
  is_overridden: boolean;
}

export interface AssistantModelSettings {
  model: string;
  configured_model: string;
  is_overridden: boolean;
  enabled: boolean;
  configured_enabled: boolean;
  is_enabled_overridden: boolean;
  is_configured: boolean;
  conversation_sharing_default_enabled: boolean;
}

export interface BillingPlan {
  id: string;
  name: string;
  description: string;
  /** @format double */
  price: number;
  /** @format int32 */
  max_projects: number;
  /** @format int32 */
  max_users: number;
  /** @format int32 */
  retention_days: number;
  /** @format int32 */
  max_events_per_month: number;
  has_premium_features: boolean;
  is_hidden: boolean;
  /** Whether the plan includes Exie. */
  has_assistant: boolean;
}

export interface ChangePasswordModel {
  current_password: string;
  password: string;
}

export interface ChangePlanRequest {
  plan_id: string;
  stripe_token?: null | string;
  last4?: null | string;
  coupon_id?: null | string;
}

export interface ChangePlanResult {
  success: boolean;
  message?: null | string;
}

export interface ClientConfiguration {
  /** @format int32 */
  version: number;
  settings: Record<string, string>;
}

export interface CountResult {
  /** @format int64 */
  total: number;
  aggregations?: null | Record<string, IAggregate>;
  data?: null | object;
}

/** An environment name that recently had events discarded because it is not listed on the project. */
export interface DiscardedEnvironment {
  /** The lowercased key for the environment, or null for events that had no environment. */
  key?: null | string;
  /** The first-seen casing of the name, or null for events that had no environment. */
  name?: null | string;
  /**
   * The number of events discarded within the retention window.
   * @format int64
   */
  count: number;
  /** @format date-time */
  last_seen_utc: string;
}

/** Stacks that look like one problem. */
export interface DuplicateStackGroup {
  project_id: string;
  project_name?: null | string;
  /** The stack with the most events, which is the best one to keep. */
  stack: RelatedStack;
  /** The others, most certain first. */
  duplicates: SimilarStack[];
}

export interface EventSubmissionSettings {
  enabled: boolean;
  configured_enabled: boolean;
  is_overridden: boolean;
}

export interface ExternalAuthInfo {
  clientId: string;
  code: string;
  /** @format uri */
  redirectUri: string;
  inviteToken?: null | string;
}

export interface HttpValidationProblemDetails {
  type?: null | string;
  title?: null | string;
  /** @format int32 */
  status?: null | number;
  detail?: null | string;
  instance?: null | string;
  errors: Record<string, string[]>;
}

/** Base interface for aggregation results. Concrete types include ValueAggregate, BucketAggregate, StatsAggregate, etc. See client-side type definitions for full type information. */
export interface IAggregate {
  /** Additional data associated with the aggregate. */
  data: Record<string, unknown>;
}

export interface Invite {
  token: string;
  /** @format email */
  email_address: string;
  /** @format date-time */
  date_added: string;
}

export interface Invoice {
  id: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  organization_id: string;
  organization_name: string;
  /** @format date-time */
  date: string;
  paid: boolean;
  status: string;
  /** @format double */
  total: number;
  items: InvoiceLineItem[];
}

export interface InvoiceGridModel {
  id: string;
  /** @format date-time */
  date: string;
  paid: boolean;
  status: string;
  /** @format double */
  total: number;
}

export interface InvoiceLineItem {
  description: string;
  date?: null | string;
  /** @format double */
  amount: number;
}

export type JsonElement = any;

export interface Login {
  /** The email address or domain username */
  email: string;
  password: string;
  invite_token?: null | string;
}

export interface MergedStack {
  /** @format date-time */
  merged_utc?: null | string;
  id: string;
  /** What the stack is, such as error or log. Stacks can only be merged with others of their type. */
  type: string;
  title: string;
  status: StackStatus;
  /** @format int64 */
  total_occurrences: number;
  /** @format date-time */
  first_occurrence: string;
  /** @format date-time */
  last_occurrence: string;
}

export interface MergeStacksRequest {
  /** The stacks to merge into this one. Their events move to it, and so do future ones. */
  stack_ids: string[];
  /**
   * The message the stacks have in common, with * where it varies, such as User * signed in. When set, future
   * messages like it go to this stack too. This adds a stacking rule to the project.
   */
  message_pattern?: null | string;
}

export interface NewBulkOperation {
  /** The action to run, e.g. events.delete. */
  type: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  organization_id: string;
  /**
   * Optionally limits the operation to one project of the organization.
   * @pattern ^[a-fA-F0-9]{24}$
   */
  project_id?: null | string;
  selection: NewBulkOperationSelection;
  /** Action specific parameters. Actions without parameters reject any value here. */
  parameters?: null | Record<string, string>;
}

export interface NewBulkOperationSelection {
  kind: BulkOperationSelectionKind;
  /** The ids to process when Kind is ids. */
  ids?: string[] | null;
  /** The search filter when Kind is filter. An empty filter matches everything in the time window. */
  filter?: null | string;
  /**
   * The time range of the filter, e.g. [now-7d TO now]. It is resolved to absolute UTC dates when the
   * operation is created.
   */
  time?: null | string;
  /** The UTC offset used to resolve Time, e.g. -5h. */
  offset?: null | string;
}

export interface NewOrganization {
  name: string;
}

export interface NewProject {
  /** @pattern ^[a-fA-F0-9]{24}$ */
  organization_id: string;
  name: string;
  delete_bot_data_enabled: boolean;
  promoted_tabs?: string[] | null;
}

export interface NewProjectEnvironment {
  /** The environment name: 1 to 64 letters, digits, periods, underscores, or hyphens, starting with a letter or digit. It is matched case-insensitively against event environments. */
  name: string;
  /** If true, events from this environment can send notifications. */
  notify: boolean;
}

export interface NewSavedView {
  /** @pattern ^[a-fA-F0-9]{24}$ */
  organization_id: string;
  name: string;
  filter?: null | string;
  time?: null | string;
  sort?: null | string;
  /** @pattern ^(?![a-f0-9]{24}$)[a-z0-9]+(?:-[a-z0-9]+)*$ */
  slug?: null | string;
  view_type: string;
  filter_definitions?: null | string;
  columns?: null | Record<string, SavedViewColumnSettings>;
  show_stats?: null | boolean;
  show_chart?: null | boolean;
  /** If true, the view will only be visible to the current user. Defaults to false. */
  is_private?: null | boolean;
}

export interface NewToken {
  /** @pattern ^[a-fA-F0-9]{24}$ */
  organization_id: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  project_id: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  default_project_id?: null | string;
  scopes: string[];
  /** @format date-time */
  expires_utc?: null | string;
  notes?: null | string;
}

export interface NewWebHook {
  /** @pattern ^[a-fA-F0-9]{24}$ */
  organization_id: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  project_id: string;
  /** @format uri */
  url: string;
  event_types: string[];
  /**
   * The schema version that should be used.
   * @pattern ^\d+(\.\d+){1,3}$
   */
  version?: null | string;
}

export interface NotDuplicateStacksRequest {
  /** The stacks that aren't the same problem as this one. They aren't suggested or merged automatically anymore. */
  stack_ids: string[];
}

export interface NotificationSettings {
  send_daily_summary: boolean;
  report_new_errors: boolean;
  report_critical_errors: boolean;
  report_event_regressions: boolean;
  report_new_events: boolean;
  report_critical_events: boolean;
}

export interface OAuthAccount {
  provider: string;
  provider_user_id: string;
  username: string;
  extra_data: Record<string, string>;
}

export interface OAuthAuthorizationServerMetadata {
  issuer: string;
  authorization_endpoint: string;
  token_endpoint: string;
  registration_endpoint: string;
  revocation_endpoint: string;
  grant_types_supported: string[];
  response_types_supported: string[];
  code_challenge_methods_supported: string[];
  token_endpoint_auth_methods_supported: string[];
  scopes_supported: string[];
  resource_documentation: string;
  client_id_metadata_document_supported: boolean;
  authorization_response_iss_parameter_supported: boolean;
}

export interface OAuthAuthorizeConsentResponse {
  client_id: string;
  client_name: string;
  redirect_uri: string;
  resource: string;
  scopes: string[];
  required_scopes: string[];
}

export interface OAuthAuthorizeForm {
  client_id: string;
  response_type: string;
  redirect_uri: string;
  scope?: null | string;
  state?: null | string;
  code_challenge: string;
  code_challenge_method: string;
  resource?: null | string;
  organization_ids?: string[] | null;
}

export interface OAuthAuthorizeResponse {
  redirect_uri: string;
}

export interface OAuthClientRegistrationRequest {
  redirect_uris?: string[] | null;
  client_name?: null | string;
  scope?: null | string;
  grant_types?: string[] | null;
  response_types?: string[] | null;
  token_endpoint_auth_method?: null | string;
}

export interface OAuthClientRegistrationResponse {
  client_id: string;
  client_name: string;
  redirect_uris: string[];
  grant_types: string[];
  response_types: string[];
  scope: string;
  token_endpoint_auth_method: string;
  /** @format int64 */
  client_id_issued_at: number;
}

export interface OAuthErrorResponse {
  error: string;
  error_description?: null | string;
}

export interface OAuthProtectedResourceMetadata {
  resource: string;
  authorization_servers: string[];
  scopes_supported: string[];
  bearer_methods_supported: string[];
  resource_documentation: string;
}

export interface OAuthRevokeForm {
  token?: null | string;
  client_id?: null | string;
}

export interface OAuthTokenForm {
  grant_type: string;
  code?: null | string;
  redirect_uri?: null | string;
  client_id?: null | string;
  code_verifier?: null | string;
  refresh_token?: null | string;
  resource?: null | string;
}

export interface OAuthTokenResponse {
  access_token: string;
  token_type: string;
  /** @format int32 */
  expires_in: number;
  refresh_token?: null | string;
  scope?: null | string;
  resource?: null | string;
}

export interface PersistentEvent {
  /**
   * Unique id that identifies an event.
   * @pattern ^[a-fA-F0-9]{24}$
   */
  id: string;
  /**
   * The organization that the event belongs to.
   * @pattern ^[a-fA-F0-9]{24}$
   */
  organization_id: string;
  /**
   * The project that the event belongs to.
   * @pattern ^[a-fA-F0-9]{24}$
   */
  project_id: string;
  /**
   * The stack that the event belongs to.
   * @pattern ^[a-fA-F0-9]{24}$
   */
  stack_id: string;
  /** Whether the event resulted in the creation of a new stack. */
  is_first_occurrence: boolean;
  /**
   * The date that the event was created in the system.
   * @format date-time
   */
  created_utc: string;
  /** Used to store primitive data type custom data values for searching the event. */
  idx?: null | Record<string, unknown>;
  /**
   * The deployment environment, such as production, staging, or development.
   * Missing or invalid names remain unspecified. Machine and runtime information is stored separately in data.@environment.
   * @pattern ^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$
   */
  environment?: null | string;
  /**
   * The event type (ie. error, log message, feature usage). Check KnownTypes for standard event types.
   * Nullable in transit; the pipeline infers a default before save. Validated as required on repository save.
   */
  type?: null | string;
  /** The event source (ie. machine name, log name, feature name). */
  source?: null | string;
  /**
   * The date that the event occurred on.
   * @format date-time
   */
  date: string;
  /** A list of tags used to categorize this event. */
  tags?: string[] | null;
  /** The event message. */
  message?: null | string;
  /** The geo coordinates where the event happened. */
  geo?: null | string;
  /**
   * The value of the event if any.
   * @format double
   */
  value?: null | number;
  /**
   * The number of duplicated events.
   * @format int32
   */
  count?: null | number;
  /** Optional data entries that contain additional information about this event. */
  data?: null | Record<string, unknown>;
  /** An optional identifier to be used for referencing this event instance at a later time. */
  reference_id?: null | string;
}

export interface PredefinedSavedViewDefinition {
  key: string;
  name: string;
  slug: string;
  viewType: string;
  filter?: null | string;
  time?: null | string;
  sort?: null | string;
  filterDefinitions?: null | JsonElement;
  columns?: null | Record<string, SavedViewColumnSettings>;
  showStats?: null | boolean;
  showChart?: null | boolean;
}

export interface ProblemDetails {
  type?: null | string;
  title?: null | string;
  /** @format int32 */
  status?: null | number;
  detail?: null | string;
  instance?: null | string;
}

export interface ProjectDiscardedEnvironments {
  /**
   * The number of days that discarded environment names are remembered.
   * @format int32
   */
  retention_days: number;
  environments: DiscardedEnvironment[];
  /**
   * Events from names beyond the per-project limit, which are counted but not listed individually.
   * @format int64
   */
  other_events: number;
  /**
   * How many different names those events came from, up to a limit.
   * @format int32
   */
  other_names: number;
  /** True when there were more other names than are counted. */
  other_names_capped: boolean;
}

/** A deployment environment that a project has chosen to list, such as production or staging. */
export interface ProjectEnvironment {
  /** The environment name in the exact casing that was entered. Matching against event environments is case-insensitive. */
  name: string;
  /** If true, events from this environment can send notifications. */
  notify: boolean;
  /** @format date-time */
  created_utc: string;
}

export interface ProjectEnvironmentSettings {
  environments: ProjectEnvironment[];
  discard_unlisted_environments: boolean;
  discard_events_without_environment: boolean;
  notify_other_environments: boolean;
}

export interface ProjectStackingSettings {
  /** The project's own stacking rules, one per line. They apply before the built-in rules. */
  rules?: null | string;
  /** The built-in rule sets and rules the project turned off, by id. */
  disabled_rules: string[];
  /**
   * The built-in rules that apply after the project's own, by platform and framework. They
   * improve over time, and the project picks up every change to a rule it hasn't turned off.
   */
  rule_sets: StackingRuleSetInfo[];
  /** The platforms of the project's recent errors, most common first. Empty when it has none. */
  platforms: string[];
  /** If true, Exie compares the project's error stacks about once a day and suggests duplicates that the rules miss. */
  assistant_duplicates_enabled: boolean;
}

export interface RecordProductTourResult {
  /** @format date-time */
  recorded_utc: string;
}

export interface RelatedStack {
  id: string;
  /** What the stack is, such as error or log. Stacks can only be merged with others of their type. */
  type: string;
  title: string;
  status: StackStatus;
  /** @format int64 */
  total_occurrences: number;
  /** @format date-time */
  first_occurrence: string;
  /** @format date-time */
  last_occurrence: string;
}

export interface ResetPasswordModel {
  password_reset_token: string;
  password: string;
}

/**
 * Per-column display settings for a saved view. All properties are optional so new settings can * be added without changing the meaning of existing saved views. */
export interface SavedViewColumnSettings {
  /** Whether the column is visible. Null means use the table default. */
  visible?: null | boolean;
  /** Whether the column fills the table's remaining width. Null or false means use fixed-width behavior. */
  auto_fill?: null | boolean;
  /** Whether cell content wraps onto multiple lines. Null or false means keep content on one line. */
  wrap?: null | boolean;
  /** How a date column shows its dates: auto, date_time, or full. Null means relative time. Other columns ignore it. */
  format?: null | string;
  /**
   * Zero-based display position. Null means use the table default order.
   * @format int32
   * @min 0
   * @max 49
   */
  position?: null | number;
  /**
   * Column width in pixels. Null means use the table default width.
   * @format int32
   * @min 48
   * @max 1200
   */
  width?: null | number;
}

export interface SeparateStackRequest {
  /** The merged stack to bring back. It gets its events back, and isn't suggested as a duplicate anymore. */
  stack_id: string;
}

export interface Signup {
  name: string;
  /** The email address or domain username */
  email: string;
  password: string;
  invite_token?: null | string;
}

export interface SimilarStack {
  /** Why it looks like the same problem, in plain words. */
  reasons: string[];
  id: string;
  /** What the stack is, such as error or log. Stacks can only be merged with others of their type. */
  type: string;
  title: string;
  status: StackStatus;
  /** @format int64 */
  total_occurrences: number;
  /** @format date-time */
  first_occurrence: string;
  /** @format date-time */
  last_occurrence: string;
}

export interface SourceMapArtifact {
  id: string;
  generated_file_url: string;
  source_map_url?: null | string;
  file_name?: null | string;
  /** @format int64 */
  size: number;
  is_auto_downloaded: boolean;
  /** @format date-time */
  created_utc: string;
  /** @format date-time */
  last_used_utc?: null | string;
}

export interface Stack {
  /**
   * Unique id that identifies a stack.
   * @pattern ^[a-fA-F0-9]{24}$
   */
  id: string;
  /**
   * The organization that the stack belongs to.
   * @pattern ^[a-fA-F0-9]{24}$
   */
  organization_id: string;
  /**
   * The project that the stack belongs to.
   * @pattern ^[a-fA-F0-9]{24}$
   */
  project_id: string;
  /** The stack type (ie. error, log message, feature usage). Check KnownTypes for standard stack types. */
  type: string;
  /** The stack status (ie. open, fixed, regressed, */
  status: StackStatus;
  /**
   * The date that the stack should be snoozed until.
   * @format date-time
   */
  snooze_until_utc?: null | string;
  /** The signature used for stacking future occurrences. */
  signature_hash: string;
  /**
   * Other signatures whose events go to this stack: the one its error got when stacking improved, and those of the stacks
   * that were merged into it.
   */
  signature_aliases?: string[] | null;
  /**
   * The stack this one was merged into. A merged stack is marked as deleted, and is only kept so the merge can be undone.
   * @pattern ^[a-fA-F0-9]{24}$
   */
  merged_into_stack_id?: null | string;
  /**
   * When the stack was merged into MergedIntoStackId.
   * @format date-time
   */
  merged_utc?: null | string;
  /**
   * Stacks that aren't duplicates of this one: someone said so, or stacking split this one from them. They aren't suggested
   * or merged automatically.
   */
  not_duplicate_stack_ids?: string[] | null;
  /** The collection of information that went into creating the signature hash for the stack. */
  signature_info: Record<string, string>;
  /** The version the stack was fixed in. */
  fixed_in_version?: null | string;
  /**
   * The date the stack was fixed.
   * @format date-time
   */
  date_fixed?: null | string;
  /** The stack title. */
  title: string;
  /**
   * The total number of occurrences in the stack.
   * @format int32
   */
  total_occurrences: number;
  /**
   * The date of the 1st occurrence of this stack in UTC time.
   * @format date-time
   */
  first_occurrence: string;
  /**
   * The date of the last occurrence of this stack in UTC time.
   * @format date-time
   */
  last_occurrence: string;
  /** The stack description. */
  description?: null | string;
  /** If true, all future occurrences will be marked as critical. */
  occurrences_are_critical: boolean;
  /**
   * True when the stack was created by an event from an environment that does not send notifications and no notifying
   * environment has reported it yet. The first occurrence in a notifying environment clears this and is reported as new.
   * Stacks created before this field existed are not pending, so they never produce a new notification for it.
   */
  is_new_notification_pending: boolean;
  /**
   * True when the stack regressed from an environment that does not send notifications and no notifying environment has
   * reported the regression yet. The first notifying occurrence clears this and is reported as the regression.
   * Changing the stack's status clears it.
   */
  is_regression_notification_pending: boolean;
  /**
   * The stack the errors of this one went to before the project's stacking rules or Exceptionless's stacking changed. This
   * stack started with its status, references and description.
   * @pattern ^[a-fA-F0-9]{24}$
   */
  previous_stack_id?: null | string;
  /** A list of references. */
  references: string[];
  /** A list of tags used to categorize this stack. */
  tags: string[];
  /** The signature used for finding duplicate stacks. (ProjectId, SignatureHash) */
  duplicate_signature: string;
  /** @format date-time */
  created_utc: string;
  /** @format date-time */
  updated_utc: string;
  is_deleted: boolean;
  allow_notifications: boolean;
}

/** Which events go to a stack, and the stacks it has to do with. */
export interface StackGrouping {
  /** Says in plain words which events go to the stack. */
  explanation: string;
  /** The stacks that were merged into this one, newest first. Their events go to this stack until they're separated. */
  merged_stacks: MergedStack[];
  /** Stacks that look like the same problem, most certain first. */
  duplicates: SimilarStack[];
  /** Stacks that someone said are different from this one, or separated from it. They aren't suggested or merged automatically. */
  not_duplicates: RelatedStack[];
  /** The stack this one was split from, because it held more than one problem. */
  previous_stack?: null | RelatedStack;
}

export interface StackingPreview {
  /**
   * How many recent errors were restacked.
   * @format int32
   */
  events_sampled: number;
  /**
   * How many stacks the sampled errors are in with the saved rules.
   * @format int32
   */
  stacks_before: number;
  /**
   * How many stacks the sampled errors would be in.
   * @format int32
   */
  stacks_after: number;
  /**
   * How many current stacks would be combined with another stack.
   * @format int32
   */
  merged_stacks: number;
  /**
   * How many current stacks would be divided into more than one stack.
   * @format int32
   */
  split_stacks: number;
  /** Examples of current stacks that would be combined, one list per combined stack. */
  merges: StackingPreviewStack[][];
  /** Examples of current stacks that would be divided. */
  splits: StackingPreviewSplit[];
  /** How many sampled errors each rule matched, by rule id (custom:line for the project's own rules). Rules that matched nothing are left out. */
  rule_hits: StackingRuleHits[];
}

export interface StackingPreviewSplit {
  stack: StackingPreviewStack;
  /** @format int32 */
  new_stack_count: number;
}

export interface StackingPreviewStack {
  id: string;
  title?: null | string;
}

/** How many sampled errors a stacking rule matched. */
export interface StackingRuleHits {
  id: string;
  /** @format int32 */
  events: number;
}

export interface StackingRuleInfo {
  /** The rule's id, such as dotnet/efcore:library-save-changes. It stays the same when the rule changes. */
  id: string;
  /** The rule, in the same syntax as the project's own rules. */
  text: string;
  /** Why the rule exists. */
  comment?: null | string;
}

export interface StackingRuleSetInfo {
  /** The rule set's id, such as dotnet/efcore. Add it to the disabled rules to turn off every rule in the set. */
  id: string;
  /** The platform the rules apply to, such as dotnet. */
  platform: string;
  /** The set's name. A platform's own rules are named base. */
  name: string;
  title: string;
  description?: null | string;
  rules: StackingRuleInfo[];
}

export interface StringValueFromBody {
  value?: null | string;
}

export interface TestStackingRules {
  /** The draft rules to test, one per line. */
  rules?: null | string;
  /** The draft built-in rule sets and rules to turn off, by id. */
  disabled_rules?: string[] | null;
}

export interface TokenResult {
  token: string;
}

export interface TrialSettings {
  blocked_email_domains: string[];
  default_blocked_email_domains: string[];
  is_default: boolean;
}

export interface UpdateAssistantConversationSharing {
  enabled?: null | boolean;
}

export interface UpdateAssistantConversationSharingSettings {
  enabled: boolean;
}

export interface UpdateAssistantEnabledSettings {
  enabled?: null | boolean;
}

export interface UpdateAssistantSettings {
  model?: null | string;
}

export interface UpdateEmailAddressResult {
  is_verified: boolean;
}

/** A class the tracks changes (i.e. the Delta) for a particular TEntityType. */
export interface UpdateEvent {
  /** @format email */
  email_address?: null | string;
  description?: null | string;
}

export interface UpdateEventSubmissionSettings {
  enabled?: null | boolean;
}

/** A class the tracks changes (i.e. the Delta) for a particular TEntityType. */
export interface UpdateProject {
  name: string;
  delete_bot_data_enabled: boolean;
  promoted_tabs?: string[] | null;
}

export interface UpdateProjectEnvironment {
  /** If true, events from this environment can send notifications. */
  notify?: null | boolean;
}

export interface UpdateProjectEnvironmentSettings {
  /** If true, events whose environment is not listed are discarded. */
  discard_unlisted_environments?: null | boolean;
  /** If true, events without an environment are also discarded. Only applies while unlisted environments are discarded. */
  discard_events_without_environment?: null | boolean;
  /** If true, events from environments that are not listed and events without an environment can send notifications. */
  notify_other_environments?: null | boolean;
}

export interface UpdateProjectStackingSettings {
  /** The project's stacking rules, one per line. Omit to keep the current rules; send an empty string to remove them. */
  rules?: null | string;
  /**
   * The built-in rule sets and rules to turn off, by id. Omit to keep the current
   * list; send an empty list to turn every built-in rule on.
   */
  disabled_rules?: string[] | null;
  /** Turns Exie's duplicate suggestions on or off. Omit to keep the current setting. Turning them on needs a plan with Exie. */
  assistant_duplicates_enabled?: null | boolean;
}

/** A class the tracks changes (i.e. the Delta) for a particular TEntityType. */
export interface UpdateSavedView {
  name?: null | string;
  filter?: null | string;
  time?: null | string;
  sort?: null | string;
  slug?: null | string;
  filter_definitions?: null | string;
  columns?: null | Record<string, SavedViewColumnSettings>;
  show_stats?: null | boolean;
  show_chart?: null | boolean;
}

export interface UpdateSavedViewDefault {
  /** @pattern ^[a-fA-F0-9]{24}$ */
  saved_view_id?: null | string;
}

export interface UpdateSavedViewOrder {
  saved_view_ids: string[];
}

/** A class the tracks changes (i.e. the Delta) for a particular TEntityType. */
export interface UpdateToken {
  is_disabled: boolean;
  notes?: null | string;
}

export interface UpdateTrialSettings {
  /** Email domains that can't start a free trial. Subdomains are blocked too. Null restores the built-in list. */
  blocked_email_domains?: string[] | null;
}

/** A class the tracks changes (i.e. the Delta) for a particular TEntityType. */
export interface UpdateUser {
  full_name: string;
  email_notifications_enabled: boolean;
}

export interface UsageHourInfo {
  /** @format date-time */
  date: string;
  /** @format int32 */
  total: number;
  /** @format int32 */
  blocked: number;
  /** @format int32 */
  discarded: number;
  /** @format int32 */
  too_big: number;
  /** @format int32 */
  deleted: number;
}

export interface UsageInfo {
  /** @format date-time */
  date: string;
  /** @format int32 */
  limit: number;
  /** @format int32 */
  total: number;
  /** @format int32 */
  blocked: number;
  /** @format int32 */
  discarded: number;
  /** @format int32 */
  too_big: number;
  /** @format int32 */
  deleted: number;
}

export interface User {
  /**
   * Unique id that identifies an user.
   * @pattern ^[a-fA-F0-9]{24}$
   */
  id: string;
  /** The organizations that the user has access to. */
  organization_ids: string[];
  /**
   * Session revocation generation, rotated when a password changes or resets, or an external login is removed or transferred away.
   * Remains null until rotation; active users with a null generation accept only matching legacy null token generations.
   * This value does not describe the password hashing format.
   */
  authentication_version?: null | string;
  password?: null | string;
  salt?: null | string;
  password_reset_token?: null | string;
  /** @format date-time */
  password_reset_token_expiration: string;
  o_auth_accounts: OAuthAccount[];
  organization_preferences: UserOrganizationPreference[];
  saved_view_orders: UserSavedViewOrderPreference[];
  product_tours: object;
  /** Gets or sets the users Full Name. */
  full_name: string;
  /** @format email */
  email_address: string;
  avatar_file_name?: null | string;
  email_notifications_enabled: boolean;
  assistant_conversation_sharing_enabled?: null | boolean;
  is_email_address_verified: boolean;
  verify_email_address_token?: null | string;
  /** @format date-time */
  verify_email_address_token_expiration: string;
  /**
   * Date the user started their one no-card trial.
   * @format date-time
   */
  trial_started_utc?: null | string;
  /** Gets or sets the users active state. */
  is_active: boolean;
  roles: string[];
  /** @format date-time */
  created_utc: string;
  /** @format date-time */
  updated_utc: string;
}

export interface UserDescription {
  /** @format email */
  email_address?: null | string;
  description?: null | string;
  /** Extended data entries for this user description. */
  data?: null | Record<string, unknown>;
}

export interface UserOrganizationPreference {
  /** @pattern ^[a-fA-F0-9]{24}$ */
  organization_id: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  default_saved_view_id: string;
}

export interface UserSavedViewOrderPreference {
  /** @pattern ^[a-fA-F0-9]{24}$ */
  organization_id: string;
  view_type: string;
  saved_view_ids: string[];
}

/** The account whose email address the link verified, which may not be the account that's signed in. */
export interface VerifyEmailAddressResult {
  email_address: string;
}

export interface ViewBackgroundTask {
  /** @pattern ^[a-fA-F0-9]{24}$ */
  id: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  organization_id: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  project_id?: null | string;
  /** What the task does, e.g. events.delete, projects.reset-data or projects.sample-data. */
  type: string;
  description: string;
  status: BackgroundTaskStatus;
  /**
   * Percent complete, 0 to 100.
   * @format int32
   */
  progress: number;
  /**
   * The item counts. All zero for tasks that only report a percent.
   * @format int64
   */
  total: number;
  /** @format int64 */
  processed: number;
  /** @format int64 */
  succeeded: number;
  /** @format int64 */
  failed: number;
  /** Whether the task can be stopped with the cancel endpoint. */
  can_cancel: boolean;
  /** What a bulk action applies to. Only set for bulk actions. */
  selection?: null | ViewBulkOperationSelection;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  created_by_user_id: string;
  /** @format date-time */
  created_utc: string;
  /** @format date-time */
  started_utc?: null | string;
  /** @format date-time */
  completed_utc?: null | string;
  /** @format date-time */
  updated_utc: string;
  message?: null | string;
}

/** What a bulk action applies to. Only set for bulk actions. */
export interface ViewBulkOperationSelection {
  kind: BulkOperationSelectionKind;
  /**
   * The number of ids when the selection is an id list.
   * @format int32
   */
  id_count?: null | number;
  filter?: null | string;
  time?: null | string;
  /**
   * The absolute start of the resolved time window.
   * @format date-time
   */
  utc_start?: null | string;
  /**
   * The absolute end of the resolved time window, never later than when the task was created.
   * @format date-time
   */
  utc_end?: null | string;
}

export interface ViewCurrentUser {
  hash?: null | string;
  has_local_account: boolean;
  o_auth_accounts: OAuthAccount[];
  organization_preferences: UserOrganizationPreference[];
  saved_view_orders: UserSavedViewOrderPreference[];
  product_tours: object;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  id: string;
  organization_ids: string[];
  full_name: string;
  /** @format email */
  email_address: string;
  avatar_url?: null | string;
  email_notifications_enabled: boolean;
  is_email_address_verified: boolean;
  is_active: boolean;
  is_invite: boolean;
  roles: string[];
}

export interface ViewOAuthGrant {
  id: string;
  client_id: string;
  application_name: string;
  is_application_disabled: boolean;
  scopes: string[];
  organization_ids: string[];
  resources: ViewOAuthGrantResource[];
  /** @format date-time */
  created_utc: string;
  /** @format date-time */
  updated_utc: string;
  /** @format date-time */
  expires_utc?: null | string;
  /** @format date-time */
  refresh_expires_utc?: null | string;
}

export interface ViewOAuthGrantResource {
  resource: string;
  scopes: string[];
  organization_ids: string[];
}

export interface ViewOrganization {
  /** @pattern ^[a-fA-F0-9]{24}$ */
  id: string;
  /** @format date-time */
  created_utc: string;
  /** @format date-time */
  updated_utc: string;
  name: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  default_saved_view_id?: null | string;
  icon_url?: null | string;
  plan_id: string;
  plan_name: string;
  plan_description: string;
  card_last4?: null | string;
  /** @format date-time */
  subscribe_date?: null | string;
  /** @format date-time */
  billing_change_date?: null | string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  billing_changed_by_user_id?: null | string;
  billing_status: BillingStatus;
  /** @format double */
  billing_price: number;
  /** @format date-time */
  trial_ends_utc?: null | string;
  /** @format int32 */
  max_events_per_month: number;
  /** @format int32 */
  bonus_events_per_month: number;
  /** @format date-time */
  bonus_expiration?: null | string;
  /** @format int32 */
  retention_days: number;
  is_suspended: boolean;
  suspension_code?: null | string;
  suspension_notes?: null | string;
  /** @format date-time */
  suspension_date?: null | string;
  has_premium_features: boolean;
  features: string[];
  /** @format int32 */
  max_users: number;
  /** @format int32 */
  max_projects: number;
  /** @format int64 */
  project_count: number;
  /** @format int64 */
  stack_count: number;
  /** @format int64 */
  event_count: number;
  invites: Invite[];
  usage_hours: UsageHourInfo[];
  usage: UsageInfo[];
  data?: null | Record<string, unknown>;
  is_throttled: boolean;
  is_over_monthly_limit: boolean;
  is_over_request_limit: boolean;
}

export interface ViewProject {
  /** @pattern ^[a-fA-F0-9]{24}$ */
  id: string;
  /** @format date-time */
  created_utc: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  organization_id: string;
  organization_name: string;
  name: string;
  delete_bot_data_enabled: boolean;
  /** The environments that the project lists, in the casing they were entered. Change them with the project environment endpoints. */
  environments: ProjectEnvironment[];
  discard_unlisted_environments: boolean;
  discard_events_without_environment: boolean;
  notify_other_environments: boolean;
  data?: null | Record<string, unknown>;
  promoted_tabs: string[];
  is_configured?: null | boolean;
  /** @format int64 */
  stack_count: number;
  /** @format int64 */
  event_count: number;
  has_premium_features: boolean;
  has_slack_integration: boolean;
  usage_hours: UsageHourInfo[];
  usage: UsageInfo[];
}

export interface ViewSavedView {
  /** @pattern ^[a-fA-F0-9]{24}$ */
  id: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  organization_id: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  user_id?: null | string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  created_by_user_id: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  updated_by_user_id?: null | string;
  predefined_key?: null | string;
  filter?: null | string;
  filter_definitions?: null | string;
  columns?: null | Record<string, SavedViewColumnSettings>;
  show_stats?: null | boolean;
  show_chart?: null | boolean;
  name: string;
  slug: string;
  time?: null | string;
  sort?: null | string;
  /** @format int32 */
  version: number;
  view_type: string;
  /** @format date-time */
  created_utc: string;
  /** @format date-time */
  updated_utc: string;
}

export interface ViewToken {
  /** @pattern ^[a-fA-F0-9]{24}$ */
  id: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  organization_id: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  project_id: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  user_id?: null | string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  default_project_id?: null | string;
  scopes: string[];
  /** @format date-time */
  expires_utc?: null | string;
  notes?: null | string;
  is_disabled: boolean;
  is_suspended: boolean;
  /** @format date-time */
  created_utc: string;
  /** @format date-time */
  updated_utc: string;
}

export interface ViewUser {
  /** @pattern ^[a-fA-F0-9]{24}$ */
  id: string;
  organization_ids: string[];
  full_name: string;
  /** @format email */
  email_address: string;
  avatar_url?: null | string;
  email_notifications_enabled: boolean;
  is_email_address_verified: boolean;
  is_active: boolean;
  is_invite: boolean;
  roles: string[];
}

export interface WebHook {
  /** @pattern ^[a-fA-F0-9]{24}$ */
  id: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  organization_id: string;
  /** @pattern ^[a-fA-F0-9]{24}$ */
  project_id: string;
  /** @format uri */
  url: string;
  event_types: string[];
  is_enabled: boolean;
  /** The schema version that should be used. */
  version: string;
  /** @format date-time */
  created_utc: string;
}

export interface WorkInProgressResult {
  workers: string[];
}
