import { fireEvent, render, screen, within } from '@testing-library/svelte';
import { describe, expect, it, vi } from 'vitest';

import type { PersistentEvent } from '../../models';

import ErrorModules from '../error-modules.svelte';
import ErrorView from './error.svelte';

vi.mock('#features/events/components/filters/index.ts', () => ({ StringTrigger: null, VersionTrigger: null }));

describe('Error view', () => {
    it('groups entries by exact name and keeps all versions visible when one matches', async () => {
        // Arrange
        const event: PersistentEvent = {
            created_utc: '2026-01-01T00:00:00Z',
            data: {
                '@error': {
                    modules: [
                        { module_id: 3, name: 'Example.App', version: '1.0.0' },
                        { name: 'Example.Tools', version: '3.0.0' },
                        { module_id: 3, name: 'Example.App', version: '1.0.0' },
                        { is_entry: true, module_id: 3, name: 'Example.App', version: '2.0.0' },
                        { name: 'example.app' },
                        { module_id: 3, version: '5.0' },
                        { module_id: 3, version: '6.0' },
                        { name: 'Example.Worker', version: '1.0.0' }
                    ],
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
        expect(screen.getByRole('heading', { name: 'Stack Trace' })).toBeVisible();
        const table = within(screen.getByRole('table', { name: 'Modules' }));
        const appRow = within(table.getByRole('row', { name: /^Example\.App / }));
        expect(table.getAllByRole('row')).toHaveLength(7);
        expect(appRow.getByText('3 entries')).toBeVisible();
        const versions = appRow.getAllByRole('listitem');
        expect(versions).toHaveLength(2);
        expect(versions[0]).toHaveTextContent('2.0.0 Entry module');
        expect(versions[1]).toHaveTextContent('1.0.0 (2 entries)');
        expect(table.getByText('example.app', { exact: true })).toBeVisible();
        expect(table.getAllByText('Unnamed module')).toHaveLength(2);
        expect(table.getByText('Example.Tools')).toBeVisible();
        expect(table.getByText('Example.Worker')).toBeVisible();

        // Act
        await fireEvent.input(screen.getByRole('searchbox', { name: 'Search modules' }), { target: { value: '2.0.0' } });

        // Assert
        expect(table.getAllByRole('row')).toHaveLength(2);
        expect(appRow.getByText('2.0.0')).toBeVisible();
        expect(appRow.getByText('1.0.0')).toBeVisible();
    });

    it('matches name, version, and hidden build hash substrings case-insensitively', async () => {
        // Arrange
        const hash = 'abcdef0123456789abcdef0123456789abcdef01';
        const assembly = { PublicKeyToken: 'b03f5f7f11d50a3a' };
        const framework = { PublicKeyToken: 'adb9793829ddae60' };
        render(ErrorModules, {
            modules: [
                { data: assembly, name: 'System.Runtime', version: `10.0.0-rc.2+${hash}` },
                { data: assembly, name: 'System.Runtime', version: '10.0.0-rc.2+123456789abc' },
                { data: framework, name: 'Microsoft.Extensions.Hosting' },
                { data: framework, is_entry: true, name: 'Microsoft.Extensions.Example.Entry' },
                { name: 'Systematic.Example' },
                { name: 'node:fs' },
                { name: '@aws-sdk/client-s3' }
            ]
        });
        const search = screen.getByRole('searchbox', { name: 'Search modules' });

        // Act
        await fireEvent.input(search, { target: { value: 'AwS-SdK/CLIENT' } });

        // Assert
        expect(screen.getByRole('status')).toHaveTextContent('1 of 6 modules match');
        expect(screen.getByText('@aws-sdk/client-s3')).toBeVisible();

        // Act
        await fireEvent.input(search, { target: { value: '0.0-RC.2' } });

        // Assert
        expect(screen.getByRole('status')).toHaveTextContent('1 of 6 modules match');

        // Act
        await fireEvent.input(search, { target: { value: ` ${hash.slice(-12).toUpperCase()} ` } });

        // Assert
        expect(screen.getByRole('status')).toHaveTextContent('1 of 6 modules match');
        const runtimeRow = within(screen.getByRole('row', { name: /^System\.Runtime/ }));
        expect(runtimeRow.getAllByRole('listitem')).toHaveLength(2);
        expect(runtimeRow.getByRole('button', { name: /Show build metadata 12345678/ })).toBeVisible();
        const build = screen.getByRole('button', { name: 'Show build metadata abcdef01… for System.Runtime' });
        expect(build.textContent?.trim()).toBe('abcdef01…');
        expect(screen.queryByText(hash, { exact: true })).not.toBeInTheDocument();

        // Act
        await fireEvent.click(build);

        // Assert
        const buildDetails = within(await screen.findByRole('dialog', { name: 'Build metadata' }));
        expect(buildDetails.getByText(hash, { exact: true })).toBeVisible();
        expect(buildDetails.getByRole('button', { name: 'Copy build metadata' })).toBeVisible();
        expect(buildDetails.getByRole('button', { name: 'Copy full version' })).toBeVisible();

        // Arrange
        await fireEvent.input(search, { target: { value: '' } });
        const toggle = screen.getByRole('switch', { name: 'Show runtime & framework modules (2)' });
        expect(toggle).not.toBeChecked();
        expect(screen.queryByText('System.Runtime')).not.toBeInTheDocument();
        expect(screen.getByText('Microsoft.Extensions.Example.Entry')).toBeVisible();
        expect(screen.getByText('Microsoft.Extensions.Hosting')).toBeVisible();
        expect(screen.getByText('Systematic.Example')).toBeVisible();

        // Act
        await fireEvent.click(toggle);

        // Assert
        expect(screen.getByRole('status')).toHaveTextContent('6 of 6 modules shown');
        expect(screen.getByText('node:fs')).toBeVisible();
        expect(screen.getByText('@aws-sdk/client-s3')).toBeVisible();
    });

    it('collapses only groups where every entry matches a known runtime identity', () => {
        // Arrange
        const modules = [
            { data: { PublicKeyToken: 'B03F5F7F11D50A3A' }, name: 'System.Runtime' },
            { data: { PublicKeyToken: '0123456789abcdef' }, name: 'Microsoft.Extensions.Custom' },
            { name: 'System.Workflow' },
            { name: 'java.internal.tools' },
            { name: 'node:fs' },
            { name: 'node:my-library' },
            { name: 'terraform.io/builtin/terraform' },
            { name: 'hashicorp/terraform' },
            { data: { PublicKeyToken: '7cec85d7bea7798e' }, name: 'System.Private.CoreLib', version: '11.0.0' },
            { name: 'System.Private.CoreLib', version: '1.0.0' },
            { name: 'node' },
            { data: { PublicKeyToken: 'adb9793829ddae60' }, name: 'Microsoft.Data.SqlClient' },
            { data: { PublicKeyToken: 'adb9793829ddae60' }, name: 'Microsoft.AspNetCore.OpenApi' },
            { data: { PublicKeyToken: 'cc7b13ffcd2ddd51' }, name: 'System.Text.Json' }
        ];

        // Act
        render(ErrorModules, { modules });

        // Assert
        expect(screen.getByRole('switch', { name: 'Show runtime & framework modules (3)' })).not.toBeChecked();
        expect(screen.queryByText('System.Runtime')).not.toBeInTheDocument();
        expect(screen.queryByText('terraform.io/builtin/terraform')).not.toBeInTheDocument();
        expect(screen.getByText('hashicorp/terraform')).toBeVisible();
        expect(screen.getByText('node:my-library')).toBeVisible();
        expect(screen.getByText('System.Text.Json')).toBeVisible();
        expect(screen.getByText('System.Private.CoreLib')).toBeVisible();
        expect(screen.getByText('System.Workflow')).toBeVisible();
        expect(screen.getByText('java.internal.tools')).toBeVisible();
        expect(screen.getByText('node', { exact: true })).toBeVisible();
        expect(screen.getByText('Microsoft.Extensions.Custom')).toBeVisible();
        expect(screen.getByText('Microsoft.Data.SqlClient')).toBeVisible();
        expect(screen.getByText('Microsoft.AspNetCore.OpenApi')).toBeVisible();
    });

    it('sorts numeric versions and prereleases in both directions and puts missing values last', async () => {
        // Arrange
        render(ErrorModules, {
            modules: [
                { name: 'Example.Adapter', version: '2.9.0' },
                { name: 'Example.Core', version: '1.0.0' },
                { name: 'Example.Core', version: '2.10.0-rc.10+abcdef01' },
                { name: 'Example.Engine', version: '2.10.0' },
                { name: 'Example.Java', version: '21.0.2+13' },
                { name: 'Example.Legacy', version: '2.10.0.19' },
                { name: 'Example.Python', version: '2.1.0.post1+local' },
                { name: 'Example.Service', version: '2.10.0-rc.2' },
                { name: 'Example.Tools', version: 'nightly' },
                { name: 'Example.Worker' }
            ]
        });
        const header = screen.getByRole('columnheader', { name: 'Reported versions' });
        const sort = within(header).getByRole('button', { name: 'Reported versions' });
        const versions = () =>
            screen
                .getAllByRole('row')
                .slice(1)
                .map((row) => {
                    const cell = within(row).getAllByRole('cell')[1];
                    return cell?.querySelector('code')?.textContent ?? cell?.textContent?.trim();
                });

        // Act
        await fireEvent.click(sort);

        // Assert
        expect(header).toHaveAttribute('aria-sort', 'descending');
        expect(versions()).toEqual([
            '21.0.2+13',
            '2.10.0.19',
            '2.10.0',
            '2.10.0-rc.10',
            '2.10.0-rc.2',
            '2.9.0',
            'nightly',
            '2.1.0.post1+local',
            'Not reported'
        ]);

        // Act
        await fireEvent.click(sort);

        // Assert
        expect(header).toHaveAttribute('aria-sort', 'ascending');
        expect(versions()).toEqual([
            '2.9.0',
            '2.10.0-rc.2',
            '2.10.0-rc.10',
            '2.10.0',
            '2.10.0.19',
            '21.0.2+13',
            '2.1.0.post1+local',
            'nightly',
            'Not reported'
        ]);

        // Arrange
        const nameHeader = screen.getByRole('columnheader', { name: 'Name' });
        const sortByName = within(nameHeader).getByRole('button', { name: 'Name' });

        // Act
        await fireEvent.click(sortByName);
        await fireEvent.click(sortByName);

        // Assert
        expect(nameHeader).toHaveAttribute('aria-sort', 'descending');
        expect(versions()[0]).toBe('Not reported');
    });
});
