import parse from 'semver/functions/parse.js';

import type { ModuleInfo } from './models/event-data';

export type ModuleSortColumn = 'name' | 'version';

const collator = new Intl.Collator('en', { numeric: true, sensitivity: 'base' });
const dotNetRuntimeModules = new Set(['mscorlib', 'netstandard']);
const dotNetFrameworkNamespaces = ['microsoft.aspnetcore', 'microsoft.csharp', 'microsoft.extensions', 'microsoft.visualbasic', 'microsoft.win32', 'system'];
// Match .NET and ASP.NET assembly identities even when the event was forwarded by another client.
const dotNetFrameworkTokens = new Set(['7cec85d7bea7798e', '31bf3856ad364e35', 'adb9793829ddae60', 'b03f5f7f11d50a3a', 'b77a5c561934e089', 'cc7b13ffcd2ddd51']);
// Public specifiers from Node's module.builtinModules. Bare names can belong to other platforms.
const nodeBuiltins = new Set([
    'node:assert',
    'node:assert/strict',
    'node:async_hooks',
    'node:buffer',
    'node:child_process',
    'node:cluster',
    'node:console',
    'node:constants',
    'node:crypto',
    'node:dgram',
    'node:diagnostics_channel',
    'node:dns',
    'node:dns/promises',
    'node:domain',
    'node:events',
    'node:ffi',
    'node:fs',
    'node:fs/promises',
    'node:http',
    'node:http2',
    'node:https',
    'node:inspector',
    'node:inspector/promises',
    'node:module',
    'node:net',
    'node:os',
    'node:path',
    'node:path/posix',
    'node:path/win32',
    'node:perf_hooks',
    'node:process',
    'node:punycode',
    'node:querystring',
    'node:readline',
    'node:readline/promises',
    'node:repl',
    'node:sea',
    'node:sqlite',
    'node:stream',
    'node:stream/consumers',
    'node:stream/promises',
    'node:stream/web',
    'node:string_decoder',
    'node:sys',
    'node:test',
    'node:test/reporters',
    'node:timers',
    'node:timers/promises',
    'node:tls',
    'node:trace_events',
    'node:tty',
    'node:url',
    'node:util',
    'node:util/types',
    'node:v8',
    'node:vm',
    'node:wasi',
    'node:worker_threads',
    'node:zlib'
]);

type ModuleRow = ReturnType<typeof describeEventModules>[number];
type ModuleVersion = ReturnType<typeof describeVersion>;

export function describeEventModules(modules: ModuleInfo[]) {
    const groups = new Map<number | string, { entryCount: number; isRuntime: boolean; name: string; versions: Map<string, ModuleVersion> }>();

    for (const [index, module] of modules.entries()) {
        const name = module.name?.trim() ?? '';
        // Missing names cannot identify a group. Submitted IDs can be missing or reused.
        const key = name || index;
        const group = groups.get(key) ?? { entryCount: 0, isRuntime: true, name, versions: new Map<string, ModuleVersion>() };
        const version = module.version?.trim() ?? '';
        const value = group.versions.get(version) ?? describeVersion(version);
        value.count++;
        value.isEntry ||= module.is_entry === true;
        group.versions.set(version, value);
        group.entryCount++;
        group.isRuntime &&= !module.is_entry && isRuntimeModule(name, module);
        groups.set(key, group);
    }

    return Array.from(groups, ([key, { entryCount, isRuntime, name, versions }]) => ({
        entryCount,
        isRuntime,
        key,
        name,
        nameLower: name.toLowerCase(),
        versions: [...versions.values()].sort((left, right) => compareVersions(left, right, -1))
    }));
}

export function sortEventModules(rows: ModuleRow[], column: ModuleSortColumn, direction: 'ascending' | 'descending') {
    const factor = direction === 'ascending' ? 1 : -1;
    return rows.toSorted((left, right) => {
        if (column === 'version') {
            // The highest reported version is displayed first and orders the whole row.
            return compareVersions(left.versions[0]!, right.versions[0]!, factor) || collator.compare(left.name, right.name);
        }

        return Number(!left.name) - Number(!right.name) || factor * collator.compare(left.name, right.name);
    });
}

function compareVersions(left: ModuleVersion, right: ModuleVersion, direction: number) {
    if (!left.version || !right.version) {
        return Number(!left.version) - Number(!right.version);
    }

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

function describeVersion(version: string) {
    const semanticVersion = parse(version);
    const build = semanticVersion?.build.length === 1 ? semanticVersion.build[0] : undefined;
    const buildHash = build && /^[a-f\d]{7,64}$/i.test(build) && /[a-f]/i.test(build) ? build : undefined;
    const versionLabel = buildHash ? version.slice(0, -buildHash.length - 1) : version;
    const release = semanticVersion ? `${semanticVersion.major}.${semanticVersion.minor}.${semanticVersion.patch}` : version.match(/^\d+(?:\.\d+)*$/)?.[0];

    return { buildHash, count: 0, isEntry: false, release, semanticVersion, version, versionLabel, versionLower: version.toLowerCase() };
}

function isRuntimeModule(name: string, module: ModuleInfo) {
    // Terraform reserves this exact source address for its built-in provider.
    if (name === 'terraform.io/builtin/terraform' || nodeBuiltins.has(name)) {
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
