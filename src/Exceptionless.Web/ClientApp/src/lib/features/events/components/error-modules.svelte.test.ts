import { fireEvent, render, screen, within } from '@testing-library/svelte';
import { describe, expect, it, onTestFinished, vi } from 'vitest';

import ErrorModules from './error-modules.svelte';

function getModuleRows() {
    return within(screen.getByRole('table', { name: 'Modules' }))
        .getAllByRole('row')
        .slice(1)
        .map((row) =>
            within(row)
                .getAllByRole('cell')
                .map((cell) => Array.from(cell.children, (version) => version.textContent).join(' | ') || cell.textContent)
        );
}

describe('Error modules', () => {
    it('groups versions by module name when IDs repeat and fields are missing', () => {
        // Arrange
        const modules = [
            { module_id: 3, name: 'Example.Tools', version: '10.0.426.9' },
            { name: 'Example.Worker' },
            { module_id: 3, name: 'Example.App', version: '1.0.0' },
            { module_id: 3, name: 'Example.App', version: '1.0.0' },
            { module_id: 3, name: 'Example.Tools', version: '10.0.426.12010' },
            { version: '5.0' }
        ];

        // Act
        render(ErrorModules, { modules });

        // Assert
        expect(getModuleRows()).toEqual([
            ['', '5.0'],
            ['Example.App', '1.0.0'],
            ['Example.Tools', '10.0.426.12010 | 10.0.426.9'],
            ['Example.Worker', '']
        ]);
        expect(screen.getByRole('columnheader', { name: 'Name' })).toHaveAttribute('aria-sort', 'ascending');
    });

    it('searches module names and versions and keeps every version of a match', async () => {
        // Arrange
        render(ErrorModules, {
            modules: [
                { name: 'Example.App', version: '1.0.0+ABCDEF0123456789' },
                { name: 'Example.App', version: '2.0.0' },
                { name: '@example/tools', version: '3.0.0' }
            ]
        });
        const search = screen.getByRole('searchbox', { name: 'Search modules' });

        // Act
        await fireEvent.input(search, { target: { value: ' abcdef01 ' } });

        // Assert
        expect(getModuleRows()).toEqual([['Example.App', '2.0.0 | 1.0.0+ABCDEF0123456789']]);
        expect(screen.getByRole('status')).toHaveTextContent('1 of 2');

        // Act
        await fireEvent.input(search, { target: { value: '@EXAMPLE' } });

        // Assert
        expect(getModuleRows()).toEqual([['@example/tools', '3.0.0']]);

        // Act
        await fireEvent.input(search, { target: { value: 'missing' } });

        // Assert
        expect(getModuleRows()).toEqual([['No modules match your search.']]);
        expect(screen.getByRole('status')).toHaveTextContent('0 of 2');
    });

    it('clears the search on Escape before the surrounding sheet can close', async () => {
        // Arrange
        const closeSheet = vi.fn();
        document.addEventListener('keydown', closeSheet);
        onTestFinished(() => document.removeEventListener('keydown', closeSheet));
        render(ErrorModules, { modules: [{ name: 'Example.App' }, { name: 'Example.Tools' }] });
        const search = screen.getByRole('searchbox', { name: 'Search modules' });
        await fireEvent.input(search, { target: { value: 'tools' } });

        // Act
        await fireEvent.keyDown(search, { key: 'Escape' });

        // Assert
        expect(search).toHaveValue('');
        expect(getModuleRows()).toHaveLength(2);
        expect(closeSheet).not.toHaveBeenCalled();

        // Act
        await fireEvent.keyDown(search, { key: 'Escape' });

        // Assert
        expect(closeSheet).toHaveBeenCalledOnce();
    });

    it('sorts by name or numeric version and reports the sorted column', async () => {
        // Arrange
        render(ErrorModules, {
            modules: [{ name: 'Example.App', version: '10.0.0' }, { name: 'Example.Tools', version: '9.0.0' }, { name: 'Example.Worker' }]
        });
        const nameHeader = screen.getByRole('columnheader', { name: 'Name' });
        const versionHeader = screen.getByRole('columnheader', { name: 'Version' });
        const getNames = () => getModuleRows().map(([name]) => name);

        // Act
        await fireEvent.click(within(versionHeader).getByRole('button', { name: 'Version' }));

        // Assert
        expect(versionHeader).toHaveAttribute('aria-sort', 'ascending');
        expect(nameHeader).not.toHaveAttribute('aria-sort');
        expect(getNames()).toEqual(['Example.Worker', 'Example.Tools', 'Example.App']);

        // Act
        await fireEvent.click(within(versionHeader).getByRole('button', { name: 'Version' }));

        // Assert
        expect(versionHeader).toHaveAttribute('aria-sort', 'descending');
        expect(getNames()).toEqual(['Example.App', 'Example.Tools', 'Example.Worker']);
    });
});
