# Spec: API Compatibility

## ADDED Requirements

### Requirement: Event submission MUST preserve existing organization overage behavior

Exceptionless event submission MUST preserve existing organization overage and API authentication behavior while adding automatic smart project throttling and optional project event budgets.

#### Scenario: Organization overage status remains unchanged

- **GIVEN** an organization has no remaining event allowance
- **WHEN** an event is submitted for a project in that organization
- **THEN** the response status code must remain the existing organization overage status code.

#### Scenario: Project smart throttling preserves queued event post compatibility

- **GIVEN** an organization has remaining event allowance and a project is under smart throttling
- **WHEN** an event post is submitted through the normal queued event submission path
- **THEN** the HTTP response should not be changed solely to report project throttling.

#### Scenario: Generic API throttle behavior is unchanged

- **GIVEN** API request throttling is enabled
- **WHEN** non-event API requests are made
- **THEN** existing generic API request throttle behavior must remain unchanged.

#### Scenario: Existing client API keys continue to authenticate

- **GIVEN** an existing project API key is used for event submission and the project has no configured event budget
- **WHEN** an event is submitted
- **THEN** authentication and authorization behavior must match existing behavior.

### Requirement: Rate-limit headers MUST NOT be repurposed for project monthly controls

Existing generic API throttle response headers MUST NOT be redefined to mean project monthly event budgets or smart project throttling.

#### Scenario: Generic API throttle headers remain request-rate headers

- **GIVEN** generic API throttling emits request-rate headers
- **WHEN** usage budget controls are added
- **THEN** those headers must continue to represent generic API request throttling behavior.

### Requirement: Organization API exposes budget alert settings

The organization API SHALL expose and support updates to budget alert settings as an additive organization field.

#### Scenario: Organization response includes budget alert settings

- **GIVEN** an organization has budget alert settings
- **WHEN** the organization is returned from the API
- **THEN** the response must include budget_alert_settings.

#### Scenario: Existing organization response remains compatible

- **GIVEN** an existing organization has no budget alert settings
- **WHEN** the organization is returned from the API
- **THEN** budget_alert_settings may be null and existing fields must remain unchanged.

#### Scenario: Authorized user updates budget alert settings

- **GIVEN** a user is authorized to update an organization
- **WHEN** the user updates budget alert settings with valid thresholds
- **THEN** the API must persist the settings and include them in the response.

#### Scenario: Invalid budget alert settings rejected

- **GIVEN** a user is authorized to update an organization
- **WHEN** the user submits invalid budget alert settings
- **THEN** the API must reject the request with a validation error.

### Requirement: Budget alert emails are asynchronous side effects

Budget alert emails are side effects of accepted usage threshold crossing and MUST not change event submission success responses.

#### Scenario: Event crosses budget alert threshold

- **GIVEN** budget alerts are enabled and an accepted event causes usage to cross a threshold
- **WHEN** the event submission completes
- **THEN** the event submission response must remain the normal accepted response.

#### Scenario: Budget alert failure does not reject event

- **GIVEN** budget alerts are enabled and budget alert queuing fails
- **WHEN** an event is submitted
- **THEN** the event must not be rejected solely because budget alert queuing failed.

### Requirement: Project API accepts event budget configuration

The project update API SHALL accept an optional project event budget configuration as an additive project field.

#### Scenario: Clear project event budget

- **GIVEN** an authorized user can update a project
- **WHEN** the user patches the project with ingest_limit set to null
- **THEN** the project event budget must be cleared.

#### Scenario: Set fixed project event budget

- **GIVEN** an authorized user can update a project
- **WHEN** the user patches the project with a fixed positive ingest_limit
- **THEN** the project must persist the fixed event budget.

#### Scenario: Set percentage project event budget

- **GIVEN** an authorized user can update a project and the organization has finite allowance
- **WHEN** the user patches the project with a valid percentage event budget
- **THEN** the project must persist the percentage event budget.

#### Scenario: Invalid fixed limit is rejected

- **GIVEN** an authorized user can update a project
- **WHEN** the user patches the project with a fixed event budget less than or equal to 0
- **THEN** the API must reject the request with a validation error.

#### Scenario: Invalid percentage limit is rejected

- **GIVEN** an authorized user can update a project
- **WHEN** the user patches the project with a percentage event budget less than or equal to 0 or greater than 100
- **THEN** the API must reject the request with a validation error.

### Requirement: Project response MUST include budget and throttling state

Project responses used by the UI MUST expose the configured project event budget, currently effective cap, and smart throttling state where available.

#### Scenario: Project has no event budget

- **GIVEN** a project has no configured event budget
- **WHEN** the project is returned from the API
- **THEN** ingest_limit must be null and effective_ingest_limit must be null.

#### Scenario: Project has fixed event budget

- **GIVEN** a project has a fixed event budget
- **WHEN** the project is returned from the API
- **THEN** effective_ingest_limit must contain the currently effective cap.

#### Scenario: Project is smart-throttled

- **GIVEN** a project is currently under smart throttling
- **WHEN** the project is returned from the API
- **THEN** the response should indicate smart throttling state where feasible.

### Requirement: Nullable complex PATCH contracts MUST be generated canonically

Organization and project settings MUST be clearable with JSON null, and their OpenAPI contracts MUST reference the canonical complex component schemas.

#### Scenario: Clear organization budget settings

- **GIVEN** an authorized user can update an organization
- **WHEN** the user patches budget_alert_settings with null
- **THEN** the settings must be cleared.

#### Scenario: Delta OpenAPI schema

- **GIVEN** a nullable complex property belongs to a Delta PATCH model
- **WHEN** OpenAPI is generated
- **THEN** the property must be represented as null or a component schema reference
- **AND** generated clients must come from that document rather than manual snapshot edits.
