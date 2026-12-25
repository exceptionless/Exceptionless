import { render, screen } from '@testing-library/svelte';
import { describe, expect, it, vi } from 'vitest';

import type { PersistentEvent } from '../../models';

import ErrorView from './error.svelte';

vi.mock('#features/events/components/filters/index.ts', () => ({ StringTrigger: null, VersionTrigger: null }));

describe('Error view', () => {
    it('lists the modules reported with the error', () => {
        // Arrange
        const event: PersistentEvent = {
            created_utc: '2026-01-01T00:00:00Z',
            data: {
                '@error': {
                    modules: [{ name: 'Example.App', version: '1.0.0' }],
                    type: 'InvalidOperationException'
                }
            },
            date: '2026-01-01T00:00:00Z',
            id: 'event-id',
            is_first_occurrence: false,
            organization_id: 'organization-id',
            project_id: 'project-id',
            stack_id: 'stack-id',
            type: 'error'
        };

        // Act
        render(ErrorView, { event, filterChanged: vi.fn() });

        // Assert
        expect(screen.getByRole('table', { name: 'Modules' })).toBeVisible();
    });
});
