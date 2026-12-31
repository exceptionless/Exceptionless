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

    it.each([
        ['part of a version and keeps the other versions', ' abcdef01 ', [['Example.App', '2.0.0 | 1.0.0+ABCDEF0123456789']], '1 of 2'],
        ['part of a name in any case', '@EXAMPLE', [['@example/tools', '3.0.0']], '1 of 2'],
        ['no module and says so', 'missing', [['No modules match your search.']], '0 of 2']
    ])('search matches %s', async (_match, query, rows, count) => {
        // Arrange
        render(ErrorModules, {
            modules: [
                { name: 'Example.App', version: '1.0.0+ABCDEF0123456789' },
                { name: 'Example.App', version: '2.0.0' },
                { name: '@example/tools', version: '3.0.0' }
            ]
        });

        // Act
        await fireEvent.input(screen.getByRole('searchbox', { name: 'Search modules' }), { target: { value: query } });

        // Assert
        expect(getModuleRows()).toEqual(rows);
        expect(screen.getByRole('status')).toHaveTextContent(count);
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
    });

    it('lets Escape close the surrounding sheet when the search is empty', async () => {
        // Arrange
        const closeSheet = vi.fn();
        document.addEventListener('keydown', closeSheet);
        onTestFinished(() => document.removeEventListener('keydown', closeSheet));
        render(ErrorModules, { modules: [{ name: 'Example.App' }] });

        // Act
        await fireEvent.keyDown(screen.getByRole('searchbox', { name: 'Search modules' }), { key: 'Escape' });

        // Assert
        expect(closeSheet).toHaveBeenCalledOnce();
    });

    it.each([
        ['ascending', 1, ['Example.Worker', 'Example.Api', 'Example.Tools', 'Example.App']],
        ['descending', 2, ['Example.App', 'Example.Api', 'Example.Tools', 'Example.Worker']]
    ])('sorts by highest version, then name, in %s order', async (direction, clicks, names) => {
        // Arrange
        render(ErrorModules, {
            modules: [
                { name: 'Example.App', version: '1.0.0' },
                { name: 'Example.App', version: '10.0.0' },
                { name: 'Example.Tools', version: '9.0.0' },
                { name: 'Example.Api', version: '9.0.0' },
                { name: 'Example.Worker' }
            ]
        });
        const versionHeader = screen.getByRole('columnheader', { name: 'Version' });

        // Act
        for (let click = 0; click < clicks; click++) {
            await fireEvent.click(within(versionHeader).getByRole('button', { name: 'Version' }));
        }

        // Assert
        expect(versionHeader).toHaveAttribute('aria-sort', direction);
        expect(screen.getByRole('columnheader', { name: 'Name' })).not.toHaveAttribute('aria-sort');
        expect(getModuleRows().map(([name]) => name)).toEqual(names);
    });
});
