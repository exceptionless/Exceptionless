import { fireEvent, render, screen } from '@testing-library/svelte';
import { describe, expect, it, vi } from 'vitest';

import type { PersistentEvent } from '../../models';
import type { ModuleInfo } from '../../models/event-data';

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

    it('lists the modules reported with the error', () => {
        // Arrange
        const event = createErrorEvent({
            '@error': { modules: [{ name: 'Example.App', version: '1.0.0' }], type: 'InvalidOperationException' }
        });

        // Act
        render(ErrorView, { event, filterChanged: vi.fn() });

        // Assert
        expect(screen.getByRole('cell', { name: 'Example.App' })).toBeVisible();
    });

    it.each([
        ['has an empty entry', [null, { name: 'Example.App' }]],
        ['has an invalid name', [{ name: { toString: null }, version: '2.0.0' }, { name: 'Example.App' }]],
        ['has an invalid version', [{ name: 'Example.Tools', version: { toString: null } }, { name: 'Example.App' }]],
        ['is an object', { 0: { name: 'Example.App' }, length: 1 }]
    ])('shows the error when the module list %s', (_case, modules) => {
        // Arrange
        const event = createErrorEvent({
            '@error': { modules: modules as ModuleInfo[], type: 'InvalidOperationException' }
        });

        // Act
        render(ErrorView, { event, filterChanged: vi.fn() });

        // Assert
        expect(screen.getByRole('cell', { name: 'InvalidOperationException' })).toBeVisible();
        if (Array.isArray(modules)) {
            expect(screen.getByRole('cell', { name: 'Example.App' })).toBeVisible();
        }
    });

    it('starts over with the module search and sort order for another stack', async () => {
        // Arrange
        const event = createErrorEvent({ '@error': { modules: [{ name: 'Example.App' }, { name: 'Example.Tools' }], type: 'InvalidOperationException' } });
        const { rerender } = render(ErrorView, { event, filterChanged: vi.fn() });
        await fireEvent.input(screen.getByRole('searchbox', { name: 'Search modules' }), { target: { value: 'tools' } });
        await fireEvent.click(screen.getByRole('button', { name: 'Name' }));

        // Act
        await rerender({ event: { ...event, id: 'other-event-id', stack_id: 'other-stack-id' } });

        // Assert
        expect(screen.getByRole('searchbox', { name: 'Search modules' })).toHaveValue('');
        expect(screen.getAllByRole('cell', { name: /^Example\./ }).map((cell) => cell.textContent)).toEqual(['Example.App', 'Example.Tools']);
    });
});
