import type { ModuleInfo } from './models/event-data';

export type ModuleSortColumn = 'name' | 'version';

interface ModuleGroupingOptions {
    isDotNetEvent?: boolean;
    userNamespaces?: string;
}

const collator = new Intl.Collator('en', { numeric: true, sensitivity: 'base' });
const dotNetRuntimeModules = new Set(['mscorlib', 'netstandard']);
const dotNetFrameworkNamespaces = ['microsoft.aspnetcore', 'microsoft.csharp', 'microsoft.extensions', 'microsoft.visualbasic', 'microsoft.win32', 'system'];
const versionPattern = /^(v?\d+(?:\.\d+)*)(-[a-z\d-]+(?:\.[a-z\d-]+)*)?(\+[a-z\d-]+(?:\.[a-z\d-]+)*)?$/i;

type ModuleRow = ReturnType<typeof describeEventModules>[number];

export function describeEventModules(modules: ModuleInfo[], { isDotNetEvent = false, userNamespaces = '' }: ModuleGroupingOptions = {}) {
    const firstVersionByName = new Map<string, string>();
    const namesWithMultipleVersions = new Set<string>();
    const userModulePrefixes = userNamespaces
        .toLowerCase()
        .split(',')
        .map((namespace) => namespace.trim())
        .filter(Boolean);

    const rows = modules.map((module, index) => {
        const name = module.name?.trim() ?? '';
        const version = module.version?.trim() ?? '';
        const [, release, prerelease, build] = version.match(versionPattern) ?? [];
        const versionLabel = build ? version.slice(0, -build.length) : version;
        const nameLower = name.toLowerCase();
        const isEntry = module.is_entry === true;
        const isRuntime = !isEntry && !userModulePrefixes.some((prefix) => nameLower.startsWith(prefix)) && isRuntimeModule(nameLower, module, isDotNetEvent);

        if (name && versionLabel) {
            const firstVersion = firstVersionByName.get(name);
            if (firstVersion === undefined) {
                firstVersionByName.set(name, versionLabel);
            } else if (firstVersion !== versionLabel) {
                namesWithMultipleVersions.add(name);
            }
        }

        // Use the submitted position because IDs can be missing or shared by multiple rows.
        return {
            build,
            index,
            isEntry,
            isRuntime,
            name,
            nameLower,
            prerelease,
            release: release?.replace(/^v/i, ''),
            version,
            versionLabel,
            versionLower: version.toLowerCase()
        };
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

function isRuntimeModule(name: string, module: ModuleInfo, isDotNetEvent: boolean) {
    if (name.startsWith('node:')) {
        return true;
    }

    const token = module.data?.PublicKeyToken;
    const hasAssemblyMetadata = typeof token === 'string' && /^[a-f\d]{16}$/i.test(token);
    return (
        (isDotNetEvent || hasAssemblyMetadata) &&
        (dotNetRuntimeModules.has(name) || dotNetFrameworkNamespaces.some((namespace) => name === namespace || name.startsWith(`${namespace}.`)))
    );
}
