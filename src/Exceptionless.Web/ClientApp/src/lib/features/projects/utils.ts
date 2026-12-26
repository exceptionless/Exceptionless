import type { ViewOrganization } from '#features/organizations/models.ts';

import { getRemainingEventLimit } from '#features/organizations/utils.ts';
import { isSameUtcMonth } from '#features/shared/dates.ts';

import type { ViewProject } from './models.ts';

/** Events the project can still store this month, within its own limit and the organization's. */
export function getRemainingProjectEventLimit(project?: ViewProject, organization?: ViewOrganization): number {
    const organizationRemaining = getRemainingEventLimit(organization);
    if (!project?.max_events_per_month) {
        return organizationRemaining;
    }

    const usage = project.usage.find((usage) => isSameUtcMonth(new Date(usage.date)));
    const projectRemaining = Math.max(project.max_events_per_month - (usage?.total ?? 0), 0);
    return organization?.max_events_per_month === -1 ? projectRemaining : Math.min(organizationRemaining, projectRemaining);
}
