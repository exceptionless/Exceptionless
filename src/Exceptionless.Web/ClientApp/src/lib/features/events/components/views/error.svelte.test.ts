import { render, screen, within } from '@testing-library/svelte';
import { describe, expect, it, vi } from 'vitest';

import type { PersistentEvent } from '../../models';

import ErrorView from './error.svelte';

vi.mock('#features/events/components/filters/index.ts', () => ({ StringTrigger: null, VersionTrigger: null }));

function createErrorEvent(data: PersistentEvent['data']): PersistentEvent {
    return {
        created_utc: '2026-01-01T00:00:00Z',
        data,
        date: '2026-01-01T00:00:00Z',
        id: 'event-id',
        is_first_occurrence: false,
        message: 'Example message',
        organization_id: 'organization-id',
        project_id: 'project-id',
        stack_id: 'stack-id',
        type: 'error'
    };
}

describe('Error view', () => {
    it('shows every detail reported with an error', () => {
        // Arrange
        const event = createErrorEvent({
            '@error': {
                code: 'EXAMPLE-42',
                data: { Region: 'example-region' },
                stack_trace: [{ declaring_type: 'ExampleService', name: 'RunExample' }],
                type: 'InvalidOperationException'
            },
            '@submission_method': 'onerror'
        });

        // Act
        render(ErrorView, { event, filterChanged: vi.fn() });

        // Assert
        expect(screen.getByRole('row', { name: 'Error Type InvalidOperationException' })).toBeVisible();
        expect(screen.getByRole('row', { name: 'Message Example message' })).toBeVisible();
        expect(screen.getByRole('row', { name: 'Code EXAMPLE-42' })).toBeVisible();
        expect(screen.getByRole('row', { name: 'Submission Method onerror' })).toBeVisible();
        expect(screen.getByText('RunExample')).toBeVisible();
        expect(screen.getByRole('heading', { name: 'Additional Data' })).toBeVisible();
        expect(screen.getByText('example-region')).toBeVisible();
        expect(screen.queryByRole('heading', { name: 'Modules' })).not.toBeInTheDocument();
    });

    it('shows the type and stack trace of a simple error', () => {
        // Arrange
        const event = createErrorEvent({
            '@simple_error': { message: 'Example message', stack_trace: 'at runExample (example.js:1:1)', type: 'TypeError' }
        });

        // Act
        render(ErrorView, { event, filterChanged: vi.fn() });

        // Assert
        expect(screen.getByRole('row', { name: 'Error Type TypeError' })).toBeVisible();
        expect(screen.getByText(/runExample/)).toBeVisible();
        expect(screen.queryByRole('heading', { name: 'Additional Data' })).not.toBeInTheDocument();
    });

    it('renders every module when IDs repeat or fields are omitted', () => {
        // Arrange
        const event = createErrorEvent({
            '@error': {
                modules: [
                    { module_id: 3, name: 'Example.App', version: '1.0.0' },
                    { name: 'Example.Tools', version: '2.0.0' },
                    { module_id: 3, name: 'Example.App', version: '1.0.0' },
                    { module_id: 3, name: 'Example.App', version: '2.0.0' },
                    { name: 'Example.Worker', version: '1.0.0' },
                    { name: 'Example.Unversioned' },
                    { version: '3.0.0' }
                ],
                type: 'InvalidOperationException'
            }
        });

        // Act
        render(ErrorView, { event, filterChanged: vi.fn() });

        // Assert
        expect(screen.getByRole('heading', { name: 'Stack Trace' })).toBeVisible();
        const modules = screen.getByRole('columnheader', { name: 'Version' }).closest('table')!;
        const rows = within(modules)
            .getAllByRole('row')
            .slice(1)
            .map((row) =>
                within(row)
                    .getAllByRole('cell')
                    .map((cell) => cell.textContent)
            );
        expect(rows).toEqual([
            ['Example.App', '1.0.0'],
            ['Example.Tools', '2.0.0'],
            ['Example.App', '1.0.0'],
            ['Example.App', '2.0.0'],
            ['Example.Worker', '1.0.0'],
            ['Example.Unversioned', ''],
            ['', '3.0.0']
        ]);
    });

    it('lists every module of a long list in the reported order', () => {
        // Arrange
        const names = Array.from({ length: 100 }, (_, index) => `Example.Module${100 - index}`);
        const event = createErrorEvent({
            '@error': { modules: names.map((name) => ({ name, version: '1.0.0' })), type: 'InvalidOperationException' }
        });

        // Act
        render(ErrorView, { event, filterChanged: vi.fn() });

        // Assert
        expect(screen.getAllByRole('cell', { name: /^Example\.Module/ }).map((cell) => cell.textContent)).toEqual(names);
    });

    it('hides the module list when it is empty', () => {
        // Arrange
        const event = createErrorEvent({ '@error': { modules: [], type: 'InvalidOperationException' } });

        // Act
        render(ErrorView, { event, filterChanged: vi.fn() });

        // Assert
        expect(screen.getByRole('row', { name: 'Error Type InvalidOperationException' })).toBeVisible();
        expect(screen.queryByRole('heading', { name: 'Modules' })).not.toBeInTheDocument();
    });
});
