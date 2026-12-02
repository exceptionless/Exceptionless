# Spec: Jobs, Notifications & Queues

## ADDED Requirements

### Requirement: Organizations may configure budget alert thresholds

Organizations SHALL be able to configure event budget alert thresholds as percentages of their effective monthly event allowance. Budget alerts are disabled by default.

#### Scenario: Existing organization has no budget alerts

- **GIVEN** an organization existed before budget alerts were introduced
- **WHEN** the organization is loaded
- **THEN** budget alerts must be treated as disabled.

#### Scenario: Enable budget alerts with thresholds

- **GIVEN** an authorized user can update an organization
- **WHEN** the user enables budget alerts with thresholds 50 and 80
- **THEN** the organization must store budget alert settings as enabled with thresholds 50 and 80.

#### Scenario: Disable budget alerts

- **GIVEN** an organization has enabled budget alerts
- **WHEN** an authorized user disables budget alerts
- **THEN** budget alert emails must no longer be sent for that organization.

### Requirement: Budget alert thresholds validate percentage values

Budget alert threshold percentages MUST be valid pre-overage warning thresholds.

#### Scenario: Reject zero threshold

- **GIVEN** an authorized user can update budget alert settings
- **WHEN** the user configures threshold 0
- **THEN** the API must reject the request with a validation error.

#### Scenario: Reject threshold at or above one hundred percent

- **GIVEN** an authorized user can update budget alert settings
- **WHEN** the user configures threshold 100 or above
- **THEN** the API must reject the request with a validation error.

#### Scenario: Enabled alerts require at least one threshold

- **GIVEN** an authorized user can update budget alert settings
- **WHEN** the user enables budget alerts with no thresholds
- **THEN** the API must reject the request with a validation error.

### Requirement: Budget alerts use effective organization allowance

Budget alert thresholds MUST be evaluated against the same effective organization event allowance used by existing usage enforcement.

#### Scenario: Threshold uses plan allowance

- **GIVEN** an organization has a monthly event allowance of 100000
- **AND** budget alerts are enabled for threshold 50
- **WHEN** the threshold event count is calculated
- **THEN** the threshold event count must be 50000.

#### Scenario: Unlimited organization has no percentage budget alert

- **GIVEN** an organization has unlimited event allowance
- **WHEN** budget alert thresholds are evaluated
- **THEN** percentage budget alerts must be inactive and no budget alert email must be sent.

### Requirement: Budget alerts send when accepted usage crosses thresholds

Budget alert emails MUST be triggered when accepted organization event usage crosses a configured threshold for the first time in a monthly usage period.

#### Scenario: Usage below threshold does not send alert

- **GIVEN** an organization has a monthly event allowance of 100000
- **AND** budget alerts are enabled for threshold 50 and accepted event usage is 49998
- **WHEN** one event is accepted
- **THEN** no budget alert email must be sent.

#### Scenario: Usage crossing threshold sends alert

- **GIVEN** an organization has a monthly event allowance of 100000
- **AND** budget alerts are enabled for threshold 50 and accepted event usage is 49999
- **WHEN** one event is accepted
- **THEN** a 50 percent budget alert email must be queued.

#### Scenario: Usage already above threshold does not resend alert

- **GIVEN** the 50 percent alert has already been sent in the current monthly usage period
- **WHEN** another event is accepted
- **THEN** another 50 percent budget alert email must not be queued.

#### Scenario: Large batch crosses multiple thresholds

- **GIVEN** budget alerts are enabled for thresholds 50 and 80 and accepted event usage is 45000
- **WHEN** a batch of 40000 events is accepted
- **THEN** both the 50 percent and 80 percent budget alert emails must be queued.

### Requirement: Budget alert emails are sent once per threshold per monthly usage period

Each configured threshold MUST generate no more than one budget alert email per organization per monthly usage period.

#### Scenario: Threshold already sent in period

- **GIVEN** the 80 percent alert was sent earlier in the current monthly usage period
- **WHEN** usage remains above 80 percent
- **THEN** no additional 80 percent budget alert email must be sent.

#### Scenario: New monthly period resets sent threshold state

- **GIVEN** an organization received an 80 percent alert in the previous monthly usage period
- **WHEN** usage crosses 80 percent in the new period
- **THEN** a new 80 percent budget alert email may be sent.

### Requirement: Budget alert emails use organization email notification eligibility

Budget alert emails MUST be sent only to organization users who are eligible for existing organization email notices.

#### Scenario: Verified user with email notifications enabled receives alert

- **GIVEN** a user belongs to an organization with a verified email and email notifications enabled
- **WHEN** a budget alert is sent for the organization
- **THEN** the user must receive the budget alert email.

#### Scenario: Unverified user does not receive alert

- **GIVEN** a user belongs to an organization and does not have a verified email address
- **WHEN** a budget alert is sent for the organization
- **THEN** the user must not receive the budget alert email.

### Requirement: Budget alerts do not block ingestion

Budget alert processing MUST not block accepted event ingestion.

#### Scenario: Alert email enqueue fails

- **GIVEN** budget alerts are enabled and usage crosses a configured threshold
- **WHEN** the budget alert email cannot be queued
- **THEN** the accepted event must not be rejected solely because the alert email failed.

### Requirement: Budget alerts preserve existing overage notifications

Budget alerts MUST not replace or suppress existing monthly/hourly overage notifications.

#### Scenario: Existing monthly overage still sends

- **GIVEN** an organization reaches or exceeds its monthly event allowance
- **WHEN** existing monthly overage notification behavior is triggered
- **THEN** the existing monthly overage email must still be sent.

### Requirement: Budget alert emails are separate from smart throttling emails

Organization budget alerts and project smart throttling notifications MUST be distinct notifications.

#### Scenario: Project throttling below budget threshold

- **GIVEN** organization budget alerts are enabled and accepted usage has not crossed a threshold
- **WHEN** a project enters smart-throttled state
- **THEN** no organization budget threshold email must be sent solely because smart throttling was applied.

### Requirement: Smart throttling MUST send project throttling notification email

- **WHEN** smart throttling is applied to a project, Exceptionless MUST send an email notification to eligible organization users.

#### Scenario: Project enters smart-throttled state

- **GIVEN** a project was not previously smart-throttled and smart throttling is applied
- **WHEN** notification processing runs
- **THEN** eligible organization users must receive a project throttling notification email.

#### Scenario: A cold batch triggers sampling

- **GIVEN** the first noisy batch in a five-minute window activates project sampling
- **WHEN** the work item runs while that activation and its allowance are current
- **THEN** eligible users receive the notice even if the accepted sample alone is below the activation threshold.

#### Scenario: A queued activation expires

- **GIVEN** a project activation expires before its notice can be delivered
- **WHEN** a later batch activates sampling again in the same usage period
- **THEN** eligible users can receive the later notice.

#### Scenario: Project remains smart-throttled

- **GIVEN** a project is already smart-throttled
- **WHEN** additional event posts are processed
- **THEN** Exceptionless must not send duplicate throttling emails for every post.

#### Scenario: User is not email-eligible

- **GIVEN** a user belongs to the organization and does not have a verified email or has notifications disabled
- **WHEN** a project throttling notification is sent
- **THEN** that user must not receive the email.

### Requirement: Budget alert crossings MUST be current and atomically deduplicated

Budget alert publication MUST compare bucket-inclusive previous/current accepted totals and atomically claim each organization-threshold-period key.

#### Scenario: Concurrent crossing

- **GIVEN** concurrent accepted batches cross the same configured threshold
- **WHEN** each publisher attempts AddAsync for the dedupe key
- **THEN** only the successful claimant may publish the alert.

#### Scenario: Alerts enabled above threshold

- **GIVEN** accepted usage already exceeds a threshold while alerts are disabled
- **WHEN** an authorized user enables that threshold
- **THEN** it must be evaluated once immediately after settings are saved.

#### Scenario: Invalid disabled threshold

- **GIVEN** budget alert settings exist but are disabled
- **WHEN** a threshold is outside 1 through 99
- **THEN** validation must reject the settings.

### Requirement: Delayed usage notifications MUST suppress stale mail

Notification handlers MUST re-check current persisted settings, plan, bucket-inclusive usage, and throttle state before sending.

#### Scenario: Budget alert becomes stale

- **GIVEN** a budget alert work item is queued
- **WHEN** the threshold is removed, alerts are disabled, usage is below the current threshold count, or the plan becomes unlimited before handling
- **THEN** the handler must not send the email.

#### Scenario: Smart throttle becomes stale

- **GIVEN** a smart-throttle work item is queued
- **WHEN** the operational kill switch is disabled or the project's current throttle state expires before handling
- **THEN** the handler must not send the email.
