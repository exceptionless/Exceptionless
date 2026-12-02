# Spec: Event Ingestion

## ADDED Requirements

### Requirement: Projects MUST be able to define optional event budgets

Exceptionless projects MUST be able to define an optional project-level event budget that caps or limits the number of accepted events for that project within the current monthly usage period.

#### Scenario: Project has no event budget

- **GIVEN** a project has no configured event budget and the organization has remaining event allowance
- **WHEN** an event is submitted for the project
- **THEN** the explicit project event budget must not block the event
- **AND** existing organization-level usage enforcement must apply.

#### Scenario: Existing projects remain uncapped

- **GIVEN** a project existed before project event budgets were introduced
- **WHEN** the project is loaded
- **THEN** its project event budget must be treated as unset.

### Requirement: Fixed project event budgets MUST cap accepted project events

A fixed project event budget MUST cap accepted event volume for a project to a configured positive integer for the current monthly usage period.

#### Scenario: Fixed project budget allows events below cap

- **GIVEN** an organization has remaining event allowance and a project has a fixed event budget of 20000 events
- **AND** the project has accepted fewer than 20000 events in the current monthly usage period
- **WHEN** an event is submitted for the project
- **THEN** the event must not be blocked by the explicit project event budget.

#### Scenario: Fixed project budget limits events at cap

- **GIVEN** an organization has remaining event allowance and a project has a fixed event budget of 20000 events
- **AND** the project has accepted 20000 events in the current monthly usage period
- **WHEN** events are submitted for the project
- **THEN** accepted events for that project must be limited by the project event budget
- **AND** blocked usage must be recorded for non-accepted events.

#### Scenario: Fixed project budget above organization allowance is clamped

- **GIVEN** an organization has a finite monthly event allowance of 10000 events
- **AND** a project has a fixed event budget of 20000 events
- **WHEN** the effective project event budget is evaluated
- **THEN** the effective project event budget must be 10000 events.

#### Scenario: Fixed project budget on unlimited organization

- **GIVEN** an organization has unlimited event allowance and a project has a fixed event budget of 20000 events
- **WHEN** the effective project event budget is evaluated
- **THEN** the effective project event budget must be 20000 events.

### Requirement: Percentage project event budgets MUST derive from organization allowance

A percentage project event budget MUST cap accepted event volume for a project to a percentage of the organization's current finite monthly event allowance.

#### Scenario: Percentage project budget computes effective cap

- **GIVEN** an organization has a finite monthly event allowance of 100000 events
- **AND** a project has a percentage event budget of 20 percent
- **WHEN** the effective project event budget is evaluated
- **THEN** the effective project event budget must be 20000 events.

#### Scenario: Percentage project budget on unlimited organization is inactive

- **GIVEN** an organization has unlimited event allowance and a project has a percentage event budget
- **WHEN** the effective project event budget is evaluated
- **THEN** the percentage project event budget must not produce an effective project cap.

### Requirement: Project event budgets MUST be caps, not reservations

Project event budgets MUST prevent a project from exceeding its cap but MUST not reserve organization event allowance for other projects.

#### Scenario: Unused project budget does not reserve events

- **GIVEN** an organization has a monthly event allowance of 100000 events
- **AND** Project A has a percentage event budget of 20 percent and uses 0 events
- **WHEN** Project B submits events
- **THEN** Project B must not be blocked solely because Project A has unused project budget.

#### Scenario: Project budget does not increase organization allowance

- **GIVEN** an organization has no remaining event allowance and a project has remaining project event budget
- **WHEN** an event is submitted for the project
- **THEN** the event must be rejected due to organization overage.

### Requirement: Project event budget exhaustion MUST limit only the capped project

- **WHEN** one project reaches its project event budget, other projects in the same organization MUST continue to be evaluated independently.

#### Scenario: One capped project does not block another project

- **GIVEN** an organization has remaining event allowance
- **AND** Project A has reached its project event budget and Project B has no project event budget
- **WHEN** an event is submitted for Project B
- **THEN** the event must not be blocked because Project A reached its budget.

#### Scenario: Multiple projects have independent budgets

- **GIVEN** an organization has remaining event allowance
- **AND** Project A has a fixed event budget of 1000 events and Project B has a fixed event budget of 2000 events
- **WHEN** Project A reaches 1000 accepted events
- **THEN** Project A must be limited by its project event budget
- **AND** Project B must continue to be evaluated against its own 2000-event budget.

### Requirement: Organization overage MUST remain the hard outer limit

Organization-level event allowance MUST remain the hard billing/usage boundary.

#### Scenario: Organization overage takes precedence

- **GIVEN** an organization has no remaining event allowance and a project has remaining project event budget
- **WHEN** an event is submitted for the project
- **THEN** the event must be rejected due to organization overage.

### Requirement: Project ingest controls MUST reuse existing usage accounting

Project budget enforcement MUST use existing project usage counters.

#### Scenario: Accepted event increments project usage

- **GIVEN** an organization has remaining event allowance and a project has remaining project event budget
- **WHEN** an event is accepted for the project
- **THEN** existing project accepted event usage must be incremented.

#### Scenario: Blocked event does not count as accepted project usage

- **GIVEN** a project has reached its project event budget
- **WHEN** an event is submitted for the project
- **THEN** accepted project usage must not increase for non-accepted events
- **AND** blocked usage must be recorded.

### Requirement: Project controls MUST support safe defaults on failure

Project budget evaluation MUST avoid introducing new ingestion failures when project data is missing or invalid.

#### Scenario: Missing project does not cause project-budget rejection

- **GIVEN** an event submission has an organization id and the project cannot be loaded
- **WHEN** project controls are evaluated
- **THEN** the system must not reject the event solely due to project budget evaluation.

#### Scenario: Invalid persisted project budget is treated as inactive

- **GIVEN** a project has an invalid persisted event budget configuration
- **WHEN** event ingestion evaluates project controls
- **THEN** the invalid project budget must be treated as inactive.

### Requirement: Completed reservations MUST preserve failed event retries

A completed reservation MUST retain the original indexes of retryable failed events until each retry has been queued. Recovery MUST skip events already counted as processed. Legacy completed records without retry metadata MUST be treated as having no pending retries.

#### Scenario: Completion side effect fails for a mixed batch

- **GIVEN** a batch contains one processed event and one retryable failure
- **WHEN** a cache operation fails after the reservation commits
- **THEN** redelivery queues only the failed event and does not increment accepted usage for the processed event again.

#### Scenario: Retry dispatch partially succeeds

- **GIVEN** a completed reservation contains multiple failed event indexes
- **WHEN** one retry is queued and acknowledged but the next enqueue fails
- **THEN** redelivery dispatches only the unacknowledged indexes.

#### Scenario: Enqueue succeeds but acknowledgement fails

- **GIVEN** a failed event has been queued for retry
- **WHEN** acknowledgement cannot be persisted
- **THEN** the event remains pending for at-least-once delivery and may be queued again, while processed events in the original batch remain completed.
