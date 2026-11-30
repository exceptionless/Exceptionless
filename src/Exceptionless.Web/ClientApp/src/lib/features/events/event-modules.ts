import parse from 'semver/functions/parse.js';

import type { ModuleInfo } from './models/event-data';

export type ModuleSortColumn = 'name' | 'version';

const collator = new Intl.Collator('en', { numeric: true, sensitivity: 'base' });
const dotNetRuntimeModules = new Set(['mscorlib', 'netstandard']);
const dotNetFrameworkNamespaces = ['microsoft.aspnetcore', 'microsoft.csharp', 'microsoft.extensions', 'microsoft.visualbasic', 'microsoft.win32', 'system'];
// Match .NET and ASP.NET assembly identities even when the event was forwarded by another client.
const dotNetFrameworkTokens = new Set(['7cec85d7bea7798e', '31bf3856ad364e35', 'adb9793829ddae60', 'b03f5f7f11d50a3a', 'b77a5c561934e089', 'cc7b13ffcd2ddd51']);

type ModuleRow = ReturnType<typeof describeEventModules>[number];

export function describeEventModules(modules: ModuleInfo[]) {
    const versionsByName = new Map<string, Set<string>>();

    const rows = modules.map((module, index) => {
        const name = module.name?.trim() ?? '';
        const version = module.version?.trim() ?? '';
        const semanticVersion = parse(version);
        const build = semanticVersion?.build.length === 1 ? semanticVersion.build[0] : undefined;
        const buildHash = build && /^[a-f\d]{7,64}$/i.test(build) && /[a-f]/i.test(build) ? build : undefined;
        const versionLabel = buildHash ? version.slice(0, -buildHash.length - 1) : version;
        const release = semanticVersion ? `${semanticVersion.major}.${semanticVersion.minor}.${semanticVersion.patch}` : version.match(/^\d+(?:\.\d+)*$/)?.[0];
        const nameLower = name.toLowerCase();
        const isEntry = module.is_entry === true;
        const isRuntime = !isEntry && isRuntimeModule(name, module);

        if (name && versionLabel) {
            const versions = versionsByName.get(name) ?? new Set<string>();
            versions.add(versionLabel);
            versionsByName.set(name, versions);
        }

        // Use the submitted position because IDs can be missing or shared by multiple rows.
        return {
            buildHash,
            index,
            isEntry,
            isRuntime,
            name,
            nameLower,
            release,
            semanticVersion,
            version,
            versionLabel,
            versionLower: version.toLowerCase()
        };
    });

    return rows.map((row) => ({ ...row, reportedVersions: row.versionLabel ? versionsByName.get(row.name) : undefined }));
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
            Number(Boolean(right.semanticVersion?.prerelease.length)) - Number(Boolean(left.semanticVersion?.prerelease.length)) ||
            (left.semanticVersion && right.semanticVersion ? left.semanticVersion.compare(right.semanticVersion) : 0) ||
            collator.compare(left.versionLabel, right.versionLabel))
    );
}

function isRuntimeModule(name: string, module: ModuleInfo) {
    if (name.startsWith('node:')) {
        return true;
    }

    const token = module.data?.PublicKeyToken;
    if (typeof token !== 'string' || !dotNetFrameworkTokens.has(token.toLowerCase())) {
        return false;
    }

    const nameLower = name.toLowerCase();
    return (
        dotNetRuntimeModules.has(nameLower) || dotNetFrameworkNamespaces.some((namespace) => nameLower === namespace || nameLower.startsWith(`${namespace}.`))
    );
}
