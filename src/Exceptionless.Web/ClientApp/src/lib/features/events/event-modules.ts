import type { ModuleInfo } from './models/event-data';

export type ModuleSortColumn = 'name' | 'version';

const collator = new Intl.Collator('en', { numeric: true, sensitivity: 'base' });
const systemModuleNames = new Set(['aws-sdk', 'microsoft', 'mscorlib', 'netstandard', 'node', 'system']);
const systemModulePrefixes = [
    '@aws-sdk/',
    '@azure/',
    '@google-cloud/',
    'awssdk.',
    'azure.',
    'google.cloud.',
    'java.',
    'jdk.',
    'microsoft.',
    'node:',
    'system.'
];
const versionPattern = /^(v?\d+(?:\.\d+)*)(-[a-z\d-]+(?:\.[a-z\d-]+)*)?(\+[a-z\d-]+(?:\.[a-z\d-]+)*)?$/i;

type ModuleRow = ReturnType<typeof describeEventModules>[number];

export function describeEventModules(modules: ModuleInfo[]) {
    const firstVersionByName = new Map<string, string>();
    const namesWithMultipleVersions = new Set<string>();

    const rows = modules.map((module, index) => {
        const name = module.name?.trim() ?? '';
        const version = module.version?.trim() ?? '';
        const [, release, prerelease, build] = version.match(versionPattern) ?? [];
        const versionLabel = build ? version.slice(0, -build.length) : version;
        const nameLower = name.toLowerCase();
        const isEntry = module.is_entry === true;
        const isSystem = !isEntry && (systemModuleNames.has(nameLower) || systemModulePrefixes.some((prefix) => nameLower.startsWith(prefix)));

        if (name && versionLabel) {
            const firstVersion = firstVersionByName.get(name);
            if (firstVersion === undefined) {
                firstVersionByName.set(name, versionLabel);
            } else if (firstVersion !== versionLabel) {
                namesWithMultipleVersions.add(name);
            }
        }

        // Use the submitted position because IDs can be missing or shared by multiple rows.
        return { build, index, isEntry, isSystem, name, nameLower, prerelease, release: release?.replace(/^v/i, ''), version, versionLabel };
    });

    return rows.map((row) => ({ ...row, hasMultipleVersions: !!row.version && namesWithMultipleVersions.has(row.name) }));
}

export function sortEventModules(rows: ModuleRow[], column: ModuleSortColumn, direction: 'ascending' | 'descending') {
    const factor = direction === 'ascending' ? 1 : -1;
    return rows.toSorted((left, right) => {
        if (!left[column] || !right[column]) {
            return Number(!left[column]) - Number(!right[column]);
        }

        return column === 'name' ? factor * collator.compare(left.name, right.name) : compareVersions(left, right, factor);
    });
}

function compareVersions(left: ModuleRow, right: ModuleRow, direction: number) {
    if (!left.release || !right.release) {
        return Number(!left.release) - Number(!right.release) || direction * collator.compare(left.versionLabel, right.versionLabel);
    }

    return (
        direction *
        (collator.compare(left.release, right.release) ||
            Number(!left.prerelease) - Number(!right.prerelease) ||
            collator.compare(left.prerelease ?? '', right.prerelease ?? ''))
    );
}
