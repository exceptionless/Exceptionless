# Spec: Event Ingestion

## ADDED Requirements

### Requirement: Smart throttling works without required user configuration

- **WHEN** the deployment enables `EnableSmartProjectThrottling`, Exceptionless MUST provide automatic smart project throttling without requiring users to configure per-project or per-stack throttling settings.

#### Scenario: No per-project throttling settings exist

- **GIVEN** the deployment has enabled smart throttling
- **AND** an organization has projects without per-project throttling settings
- **WHEN** one project starts sending a large event spike
- **THEN** Exceptionless should still be able to apply smart throttling automatically.

#### Scenario: UI does not require many throttling options

- **GIVEN** smart throttling is available
- **WHEN** a user views organization or project usage settings
- **THEN** the UI must not require the user to configure many low-level throttling parameters before smart throttling can protect the organization.

### Requirement: Smart throttling uses remaining allowance and remaining time

Smart throttling MUST calculate allowed throughput using the organization's remaining monthly event allowance and the time remaining in the monthly usage period.

#### Scenario: Organization has substantial allowance remaining late in the month

- **GIVEN** an organization is late in the monthly usage period
- **AND** the organization still has substantial event allowance remaining
- **WHEN** smart throttling calculates allowed throughput
- **THEN** the calculation must account for remaining event allowance
- **AND** must not rely only on the static monthly plan size divided by the original month duration.

#### Scenario: Organization has little allowance remaining

- **GIVEN** an organization has little event allowance remaining
- **WHEN** smart throttling calculates allowed throughput
- **THEN** the allowed throughput should decrease to protect the remaining monthly allowance.

### Requirement: Smart throttling isolates noisy projects where possible

- **WHEN** one project is responsible for a usage spike, smart throttling MUST apply to that project where possible rather than fully throttling the entire organization.

#### Scenario: One project spikes

- **GIVEN** an organization has Project A and Project B
- **AND** Project A sends a large event spike
- **AND** Project B remains within normal usage
- **WHEN** smart throttling is applied
- **THEN** Project A may be throttled or sampled
- **AND** Project B must not be blocked solely because Project A spiked.

#### Scenario: Multiple projects spike

- **GIVEN** an organization has multiple projects
- **AND** more than one project exceeds smart throttling criteria
- **WHEN** smart throttling is applied
- **THEN** each noisy project may be evaluated and throttled independently.

### Requirement: Smart throttling preserves a sample of events

- **WHEN** a project is smart-throttled and the organization still has remaining monthly allowance, Exceptionless MUST continue accepting a small sample of events for that project.

#### Scenario: Project is throttled but organization has allowance

- **GIVEN** an organization has remaining monthly event allowance
- **AND** a project is under smart throttling
- **WHEN** events are submitted for that project
- **THEN** Exceptionless must accept a small sample of events
- **AND** must block or discard the remainder according to usage accounting rules.

#### Scenario: Sample rate remains small

- **GIVEN** a project is under smart throttling
- **WHEN** the accepted sample is calculated
- **THEN** the accepted sample should be within the intended 1 to 5 percent range
- **UNLESS** a lower organization or project hard limit leaves fewer events available.

#### Scenario: Organization allowance exhausted

- **GIVEN** an organization has no remaining monthly event allowance
- **AND** a project is under smart throttling
- **WHEN** events are submitted for that project
- **THEN** existing organization overage behavior must apply
- **AND** smart throttling must not allow sampled events beyond the organization hard allowance.

### Requirement: Smart throttling operates after event posts are parsed

Smart project throttling MUST be evaluated in a processing path that knows the number of events in the post so it can accept a sample and block the remainder.

#### Scenario: Batch contains more events than allowed

- **GIVEN** a queued event post contains many events
- **AND** smart throttling allows only a sample
- **WHEN** the event post is processed
- **THEN** the processor must process only the sampled/allowed events
- **AND** must record blocked usage for the rest.

#### Scenario: Full request rejection would prevent sampling

- **GIVEN** an event post would otherwise be rejected entirely by project-level throttling
- **WHEN** the organization still has remaining allowance
- **THEN** the system should prefer sampled processing over full request rejection.

### Requirement: Smart throttling sends project throttling notification

- **WHEN** smart throttling is applied to a project, Exceptionless MUST send an email notification to eligible organization users.

#### Scenario: Project enters smart-throttled state

- **GIVEN** a project was not previously smart-throttled
- **AND** smart throttling is applied to the project
- **WHEN** notification processing runs
- **THEN** eligible organization users must receive a project throttling notification email.

#### Scenario: Project remains smart-throttled

- **GIVEN** a project is already smart-throttled
- **WHEN** additional event posts are processed while the project remains throttled
- **THEN** Exceptionless must not send duplicate throttling emails for every post.

#### Scenario: User is not email-eligible

- **GIVEN** a user belongs to the organization
- **AND** the user does not have a verified email address or has email notifications disabled
- **WHEN** a project throttling notification is sent
- **THEN** that user must not receive the email.

### Requirement: Smart throttling usage accounting remains accurate

Smart throttling MUST record accepted, blocked, and discarded event counts consistently with existing usage accounting.

#### Scenario: Sampled events accepted

- **GIVEN** a project is smart-throttled
- **WHEN** a sample of events is accepted
- **THEN** accepted organization and project usage must increase by the number of processed events.

#### Scenario: Non-sampled events blocked

- **GIVEN** a project is smart-throttled
- **WHEN** some events in a post are not accepted due to throttling
- **THEN** blocked usage must increase by the number of non-accepted events.

#### Scenario: Budget alerts use accepted events only

- **GIVEN** budget alerts are enabled and a project is smart-throttled
- **WHEN** non-sampled events are blocked
- **THEN** blocked events must not count as accepted usage for organization budget alert thresholds.

### Requirement: Smart throttling does not replace explicit project budgets

Automatic smart throttling MUST coexist with optional project event budgets.

#### Scenario: Project has no explicit budget

- **GIVEN** a project has no configured project event budget
- **WHEN** the project spikes
- **THEN** automatic smart throttling may still apply.

#### Scenario: Project has explicit budget

- **GIVEN** a project has an explicit project event budget and automatic smart throttling also applies
- **WHEN** events are processed
- **THEN** the number of events accepted must not exceed the lowest applicable allowance from organization hard limit, project budget, and smart throttling sample.

### Requirement: Projects MUST be able to define optional event budgets

Exceptionless projects MUST be able to define an optional project-level event budget that caps or limits the number of accepted events for that project within the current monthly usage period.

#### Scenario: Project has no event budget

- **GIVEN** a project has no configured event budget and the organization has remaining event allowance
- **WHEN** an event is submitted for the project
- **THEN** the explicit project event budget must not block the event
- **AND** existing organization-level usage enforcement and automatic smart throttling must apply.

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

Project budget and smart throttling enforcement MUST use existing project usage counters.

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

Project budget and smart throttling evaluation MUST avoid introducing new ingestion failures when project data is missing or invalid.

#### Scenario: Missing project does not cause project-budget rejection

- **GIVEN** an event submission has an organization id and the project cannot be loaded
- **WHEN** project controls are evaluated
- **THEN** the system must not reject the event solely due to project budget evaluation.

#### Scenario: Invalid persisted project budget is treated as inactive

- **GIVEN** a project has an invalid persisted event budget configuration
- **WHEN** event ingestion evaluates project controls
- **THEN** the invalid project budget must be treated as inactive.

### Requirement: Project ingest controls MUST prefer sampled processing over full request rejection

Project-level ingest controls MUST preserve sampled visibility where possible.

#### Scenario: Queued event post contains many project events

- **GIVEN** an event post has been queued and the project is over its smart throttling allowance
- **AND** the organization still has remaining allowance
- **WHEN** the event post is processed
- **THEN** the job should process an allowed sample and record blocked usage for non-sampled events.

#### Scenario: Middleware cannot sample project events

- **GIVEN** a project-level condition would require preserving only 1 to 5 percent of events
- **WHEN** the request is still in middleware before parsing
- **THEN** middleware must not be the only enforcement layer.

### Requirement: Smart throttling MUST use stable five-percent sampling

Automatic project throttling MUST select events with a stable five-percent hash sample across the complete parsed post.

#### Scenario: Single-event post is genuinely sampled

- **GIVEN** a project is smart-throttled and the organization has remaining allowance
- **WHEN** repeated single-event posts with stable distinct identities are processed
- **THEN** approximately five percent must be accepted over time
- **AND** no per-post minimum may force every single event through.

#### Scenario: Nonaccepted events are counted once

- **GIVEN** organization allowance, explicit project budget, and smart sampling are evaluated for one parsed post
- **WHEN** the final accepted set is selected
- **THEN** every event outside that set must increment blocked usage exactly once
- **AND** those events must not also increment discarded usage.

### Requirement: Smart throttling MUST be cheap and operationally disableable

Automatic project throttling MUST use bucket-inclusive totals, five-minute remaining windows, the existing ten-times burst tolerance, and current noisy-project fair share.

#### Scenario: Normal unlimited traffic avoids extra work

- **GIVEN** an organization has unlimited allowance and the project has no explicit cap
- **WHEN** ingestion evaluates the already-loaded organization and project
- **THEN** it must not reload either model or query the organization project count.

#### Scenario: Automatic sampling is not enabled

- **GIVEN** EnableSmartProjectThrottling is unset or false
- **WHEN** a noisy project submits events
- **THEN** automatic sampling must be bypassed
- **AND** explicit project and organization limits must remain enforced.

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
