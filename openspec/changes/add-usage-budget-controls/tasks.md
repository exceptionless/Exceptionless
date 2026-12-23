# Tasks: Add Usage Budget Controls

## OpenSpec

- [x] 1. Create OpenSpec change
    * Create proposal, design, tasks, and spec deltas for:
        * organization budget alerts
        * project event budgets
        * API compatibility
        * organization/project auth behavior
    * Verification:
        * openspec validate add-usage-budget-controls --strict --no-interactive

## Backend model and API contract

- [x] 2. Add organization budget alert settings model
    * Add OrganizationBudgetAlertSettings.
    * Add nullable BudgetAlertSettings to Organization.
    * Validate every present threshold as 1-99 even while disabled; enabled settings require at least one threshold.
    * Verification:
        * dotnet build
        * Add model/validation tests if existing model validation tests are available.
- [x] 3. Add budget alert settings to organization API contract
    * Add BudgetAlertSettings to ViewOrganization.
    * Prefer adding UpdateOrganization with Name and BudgetAlertSettings.
    * Update OrganizationController generic update DTO if using UpdateOrganization.
    * Regenerate generated API and Svelte schemas.
    * Verification:
        * dotnet build
        * dotnet test -- --filter-class OrganizationControllerTests
        * cd src/Exceptionless.Web/ClientApp && npm ci && npm run check
- [x] 4. Add project event budget domain model
    * Add ProjectIngestLimit and ProjectIngestLimitType under src/Exceptionless.Core/Models/.
    * Add nullable Project.IngestLimit.
    * Add validation for fixed and percentage modes.
    * Verification:
        * dotnet build
        * Add/adjust serializer tests if project model serialization coverage exists.
- [x] 5. Add project event budget to project DTOs
    * Add ProjectIngestLimit? IngestLimit to UpdateProject.
    * Add ProjectIngestLimit? IngestLimit to ViewProject.
    * Add int? EffectiveIngestLimit to ViewProject.
    * Ensure Mapperly maps the new fields or add explicit mapping if required.
    * Verification:
        * dotnet build
        * dotnet test -- --filter-class ProjectControllerTests
- [x] 6. Regenerate OpenAPI and Svelte generated types
    * Regenerate src/Exceptionless.Web/ClientApp/src/lib/generated/api.ts.
    * Regenerate src/Exceptionless.Web/ClientApp/src/lib/generated/schemas.ts.
    * Confirm UpdateOrganization, ViewOrganization, UpdateProject, ViewProject, and validation schemas include new fields.
    * Generate nullable complex Delta properties as `null | $ref` from the canonical transformer and add regression coverage.
    * Verification:
        * dotnet build
        * cd src/Exceptionless.Web/ClientApp && npm ci && npm run check

## Organization budget alert emails

- [x] 7. Add budget alert threshold calculation
    * Use the same effective organization allowance as existing usage enforcement.
    * Support configured percentage thresholds from 1 through 99.
    * Treat thresholds as inactive for unlimited organizations.
    * Verification:
        * Add tests to UsageServiceTests.
        * dotnet test -- --filter-class UsageServiceTests
- [x] 8. Publish budget alert messages when thresholds are crossed
    * Add OrganizationBudgetAlert message.
    * In UsageService.IncrementTotalAsync, detect threshold crossings after accepted event usage increments.
    * Compare bucket-inclusive previous/current totals and immediately evaluate newly enabled thresholds after settings save.
    * Publish one message per crossed threshold.
    * Do not publish repeatedly after threshold was already sent in the current monthly usage period.
    * Verification:
        * Tests:
            * below threshold does not publish
            * crossing threshold publishes
            * already-sent threshold does not publish
            * batch crossing multiple thresholds publishes each crossed threshold
        * dotnet test -- --filter-class UsageServiceTests
- [x] 9. Add budget alert dedupe
    * Add dedupe key per organization, threshold, and monthly usage period.
    * Atomically claim each key with `AddAsync` and set TTL through the end of the monthly usage period plus a safety buffer.
    * Prefer non-blocking behavior if dedupe cache fails.
    * Verification:
        * Add tests for one-email-per-threshold-per-period behavior.
        * dotnet test -- --filter-class UsageServiceTests
- [x] 10. Add budget alert work item and subscriber
    * Add OrganizationBudgetAlertWorkItem.
    * Add startup subscriber that turns OrganizationBudgetAlert messages into work items.
    * Add work item handler that loads organization/users and sends emails.
    * Re-check current organization budget alert settings before sending.
    * Re-check current usage and effective plan allowance before sending stale queued work.
    * Verification:
        * dotnet test -- --filter-class OrganizationBudgetAlertWorkItemHandlerTests
        * If no dedicated handler test class exists, add one.
- [x] 11. Add budget alert mailer method and template
    * Add IMailer.SendOrganizationBudgetAlertAsync.
    * Implement the method in Mailer.
    * Add organization-budget-alert.html template.
    * Include current usage, threshold percentage, threshold event count, event limit, remaining events, and links to organization usage/billing.
    * Verification:
        * Mailer/template rendering test if existing template tests exist.
        * dotnet build

## Optional project event budgets

- [x] 17. Refactor UsageService events-left calculation
    * Make one allowance decision from the organization/project models already loaded by EventPostsJob.
    * Bulk-read bucket-inclusive organization/project totals using existing project-aware cache key helpers.
    * Preserve current organization behavior.
    * Verification:
        * Add tests for organization-only events-left behavior to ensure no regression.
        * dotnet test -- --filter-class UsageServiceTests
- [x] 18. Add project effective budget calculation
    * Implement effective fixed budget calculation.
    * Implement effective percentage budget calculation.
    * Clamp fixed budgets to finite organization allowance during enforcement.
    * Treat percentage budgets as inactive when organization allowance is unlimited.
    * Verification:
        * dotnet test -- --filter-class UsageServiceTests
- [x] 19. Add parsed-event ingest allowance result
    * Add EventIngestAllowanceResult.
    * Add UsageService.GetEventIngestAllowanceAsync(Organization organization, Project project) or equivalent without repository reloads.
    * Return event count allowed, organization remaining, project remaining, and effective project budget.
    * Verification:
        * Tests:
            * no project id or missing project falls back safely
            * no project budget uses the organization allowance
            * fixed budget limits allowed event count
            * percentage budget computes effective cap from organization allowance
            * organization overage takes precedence over project controls
        * dotnet test -- --filter-class UsageServiceTests

## Middleware and event processing

- [x] 20. Keep OverageMiddleware as coarse gate
    * Preserve existing status codes for organization overage, disabled submission, missing content length, oversized posts, and unauthorized organization context.
    * Verification:
        * dotnet test -- --filter-class OverageMiddlewareTests
- [x] 21. Update EventPostsJob for project-budget allowance
    * After parsing events, ask UsageService for allowed event count.
    * Process only allowed events.
    * Increment blocked usage for non-accepted events.
    * Increment blocked usage once after all applicable controls have selected the final accepted set.
    * Increment accepted usage only for processed events.
    * Verification:
        * dotnet test -- --filter-class EventPostsJobTests

## Backend API tests

- [x] 22. Add OrganizationController tests for budget alert settings
    * Test enabling budget alerts with thresholds.
    * Test disabling budget alerts.
    * Test threshold normalization/deduplication.
    * Test invalid thresholds reject.
    * Test unauthorized organization update remains rejected.
    * Verification:
        * dotnet test -- --filter-class OrganizationControllerTests
- [x] 23. Add ProjectController tests for event budget update behavior
    * Test setting fixed event budget.
    * Test setting percentage event budget.
    * Test clearing event budget.
    * Test invalid fixed budget rejects.
    * Test invalid percentage rejects.
    * Test percentage budget rejects for unlimited organization or is marked inactive according to final implementation decision.
    * Verification:
        * dotnet test -- --filter-class ProjectControllerTests
- [x] 24. Add event submission integration tests
    * Verify organization overage behavior remains unchanged.
    * Verify uncapped projects continue under the organization limit.
    * Verify crossing budget alert thresholds does not change accepted event response.
    * Verification:
        * dotnet test -- --filter-class EventControllerTests
        * dotnet test -- --filter-class EventPostsJobTests
- [x] 25. Update HTTP samples if contracts are changed
    * Update tests/http/*.http samples for organization update/get if organization request/response examples exist.
    * Update tests/http/*.http samples for project update/get if project request/response examples exist.
    * Verification:
        * Manual review of tests/http/*.http.
        * dotnet build

## Svelte UI

- [x] 26. Add budget alerts UI to Organization Usage page
    * Update src/Exceptionless.Web/ClientApp/src/routes/(app)/organization/[organizationId]/usage/+page.svelte.
    * Add card for enabling/disabling budget alerts.
    * Add threshold editor with default suggestions of 50 and 80.
    * Use TanStack Form, Zod, existing shadcn components, accessible labels/live errors, and explicit loading/saving states.
    * Show computed event counts for each threshold.
    * Disable percentage alerts for unlimited organizations.
    * Use existing organization API query/mutation patterns.
    * Verification:
        * cd src/Exceptionless.Web/ClientApp && npm run check
        * cd src/Exceptionless.Web/ClientApp && npm run lint
        * Manual localhost QA on Organization Settings → Usage.
- [x] 27. Add project event budget UI component
    * Create src/Exceptionless.Web/ClientApp/src/lib/features/projects/components/project-ingest-limit-card.svelte.
    * Support Off, Fixed, and Percentage modes.
    * Show computed effective cap.
    * Show current project usage against cap when active.
    * Show fixed-cap warning when fixed cap exceeds current organization allowance.
    * Disable percentage mode when organization allowance is unlimited.
    * Reject truncated fixed-limit decimals and enforce backend-identical fixed/percentage ranges.
    * Verification:
        * cd src/Exceptionless.Web/ClientApp && npm ci && npm run check
        * cd src/Exceptionless.Web/ClientApp && npm run lint
- [x] 29. Integrate project card into Project Usage page
    * Add the card to src/Exceptionless.Web/ClientApp/src/routes/(app)/project/[projectId]/usage/+page.svelte.
    * Use existing getProjectQuery, getOrganizationQuery, and updateProject mutation.
    * Invalidate/update project query data after saving.
    * Verification:
        * cd src/Exceptionless.Web/ClientApp && npm run check
        * Manual localhost QA on /project/{projectId}/usage
- [x] 30. Update project usage chart limit/status display
    * Use effective_ingest_limit as the chart limit when present.
    * Otherwise preserve existing organization limit behavior.
    * Label the limit line as Project Limit or Organization Limit.
    * Verification:
        * Manual localhost QA with:
            * no project budget
            * fixed project budget
            * percentage project budget
        * Confirm chart remains readable and accessible.
- [x] 31. Add frontend tests for budget control helpers
    * Test organization budget alert threshold normalization.
    * Test organization budget alert threshold validation.
    * Test budget alert computed event counts.
    * Test project budget mode-to-payload conversion.
    * Test project percentage cap calculation display.
    * Test fixed cap warning.
    * Verification:
        * cd src/Exceptionless.Web/ClientApp && npm run test:unit

## Compatibility and validation

- [x] 32. Verify existing request throttling remains unchanged
    * Confirm ThrottlingMiddleware behavior and tests are unchanged unless incidental generated code changes require updates.
    * Verification:
        * dotnet test -- --filter-class ThrottlingMiddlewareTests
- [x] 33. Verify existing overage notification remains unchanged
    * Confirm existing PlanOverage monthly/hourly paths continue to enqueue and send existing organization notices.
    * Verification:
        * Existing organization notification tests if present.
        * New budget alert work item tests.
- [x] 34. Verify no Elasticsearch mapping/reindex is required
    * Confirm budget alert settings and project event budget are not used for organization/project search/filter/sort.
    * Confirm no organization/project index version bump is required.
    * Verification:
        * Code review checklist item.
- [x] 35. Local dogfood budget alerts
    * Run local stack with aspire run or Exceptionless.AppHost.
    * Use local QA URL only: http://localhost:7110.
    * Enable budget alerts for a low threshold.
    * Submit events until threshold is crossed.
    * Confirm budget alert work item/email is queued.
    * Confirm alert does not send twice for same threshold in same monthly period.
    * Confirm disabling alerts prevents future sends.
    * Verification:
        * Manual QA notes in PR.
- [x] 36. Local dogfood project budgets
    * Run local stack with aspire run or Exceptionless.AppHost.
    * Use local QA URL only: http://localhost:7110.
    * Configure a low fixed budget on a project.
    * Submit events until budget is reached.
    * Confirm:
        * project is limited
        * blocked usage increases
        * another project can still ingest events
        * clearing the budget restores behavior
    * Verification:
        * Manual QA notes in PR.

## Final validation

- [x] 37. Run targeted validation
    * Keep budget-specific tests out of UsageServiceTests.cs so the existing file does not grow past 1,000 lines.
    * Commands:
        * dotnet build
        * dotnet test -- --filter-class UsageServiceTests
        * dotnet test -- --filter-class OverageMiddlewareTests
        * dotnet test -- --filter-class OrganizationControllerTests
        * dotnet test -- --filter-class ProjectControllerTests
        * dotnet test -- --filter-class OrganizationBudgetAlertWorkItemHandlerTests
        * dotnet test -- --filter-class EventControllerTests
        * dotnet test -- --filter-class EventPostsJobTests
        * dotnet test -- --filter-class ThrottlingMiddlewareTests
        * cd src/Exceptionless.Web/ClientApp && npm ci && npm run check
        * cd src/Exceptionless.Web/ClientApp && npm run lint
        * cd src/Exceptionless.Web/ClientApp && npm run test:unit
- [x] 38. Run OpenSpec validation
    * Command:
        * openspec validate add-usage-budget-controls --strict --no-interactive
- [x] 39. Run full validation before merge
    * Commands:
        * dotnet test
        * cd src/Exceptionless.Web/ClientApp && npm ci && npm run check && npm run lint && npm run test:unit && npm run build
        * openspec validate --all --strict --no-interactive
        * git diff --check
    * Re-run the thermo-nuclear review against `origin/main...HEAD` and require no structural, hot-path, file-size, or generated-artifact drift blockers.
