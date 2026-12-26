import { render, screen } from '@testing-library/svelte';
import { describe, expect, it } from 'vitest';

import type { ElasticsearchSnapshotRetention } from '#features/admin/models.ts';

import SnapshotRetention from './snapshot-retention.svelte';

const oldestSnapshotUtc = '2026-06-22T13:59:59Z';

function getSentences(): string[] {
    return screen.getAllByText(/snapshots/i, { selector: 'p' }).map((sentence) => sentence.textContent?.replace(/\s+/g, ' ').trim() ?? '');
}

describe('SnapshotRetention', () => {
    it('describes the retention period and oldest snapshot of each policy', () => {
        // Arrange
        const retention: ElasticsearchSnapshotRetention[] = [
            {
                expire_after_milliseconds: 30 * 24 * 60 * 60 * 1000,
                max_count: 50,
                min_count: 5,
                oldest_snapshot_utc: oldestSnapshotUtc,
                policy: 'daily',
                repository: 'ex-daily',
                snapshot_count: 1234
            },
            { expire_after_milliseconds: 60 * 60 * 1000, oldest_snapshot_utc: oldestSnapshotUtc, policy: 'hourly', repository: 'ex-hourly', snapshot_count: 1 },
            { max_count: 12, policy: 'monthly', repository: 'ex-monthly', snapshot_count: 0 },
            { min_count: 5, policy: 'yearly', repository: 'ex-yearly', snapshot_count: 0 },
            { policy: 'weekly', repository: 'ex-weekly', snapshot_count: 0 },
            { oldest_snapshot_utc: oldestSnapshotUtc, repository: 'ex-weekly', snapshot_count: 2 }
        ];

        // Act
        render(SnapshotRetention, { retention });

        // Assert
        const [daily, hourly, monthly, yearly, weekly, unmanaged] = getSentences();
        expect(daily).toMatch(
            /^daily keeps snapshots for 30 days\. It keeps at least 5 and at most 50 snapshots\. The oldest of 1,234 current snapshots is from Jun 22, 2026, .+ago.*\)\.$/
        );
        expect(hourly).toMatch(/^hourly keeps snapshots for 1 hour\. The oldest of 1 current snapshot is from Jun 22, 2026/);
        expect(monthly).toBe('monthly keeps at most 12 snapshots. There are no snapshots yet.');
        expect(yearly).toBe('yearly has no retention period, so its snapshots are kept until someone deletes them. There are no snapshots yet.');
        expect(weekly).toBe('weekly has no retention period, so its snapshots are kept until someone deletes them. There are no snapshots yet.');
        expect(unmanaged).toMatch(
            /^Snapshots in ex-weekly without a retention policy are kept until someone deletes them\. The oldest of 2 current snapshots is from/
        );
    });

    it('says so when the policies could not be loaded', () => {
        // Arrange
        const retention = null;

        // Act
        render(SnapshotRetention, { retention });

        // Assert
        expect(screen.getByText('The snapshot retention policies could not be loaded.')).toBeInTheDocument();
    });
});
