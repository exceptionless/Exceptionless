import type { ViewOrganization } from '#features/organizations/models.ts';

import { getRemainingEventLimit } from '#features/organizations/utils.ts';
import { isSameUtcMonth } from '#features/shared/dates.ts';

import type { ViewProject } from './models.ts';

/** Events the project can still store this month, within its own limit and the organization's. */
export function getRemainingProjectEventLimit(project?: ViewProject, organization?: ViewOrganization): number {
    const organizationRemaining = getRemainingEventLimit(organization);
    if (!project?.max_events_per_month && !project?.max_events_percent) {
        return organizationRemaining;
    }

    // The current month's limit is the lowest that applies to the project, or -1 when there is none.
    const usage = project.usage.find((usage) => isSameUtcMonth(new Date(usage.date)));
    if (!usage || usage.limit < 0) {
        return organizationRemaining;
    }

    const projectRemaining = Math.max(usage.limit - usage.total, 0);
    return organization?.max_events_per_month === -1 ? projectRemaining : Math.min(organizationRemaining, projectRemaining);
}
