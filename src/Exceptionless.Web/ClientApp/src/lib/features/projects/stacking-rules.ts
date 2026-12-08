/** A built-in rule the project turned off or overrides that has changed since the project saved it. */
export interface ChangedBuiltInRule {
    /** The rule's id now, or null when it was removed. */
    currentId: null | string;
    kind: 'off' | 'override';
    /** The id the project saved. */
    savedId: string;
}

/** Built-in rule ids that changed, mapped to the current id, or to null for a removed rule. */
export type RenamedRules = Readonly<Record<string, null | string>>;

const OVERRIDES_PATTERN = /^\s*#\s*overrides\s+(\S+)\s*$/i;

/** Adds a built-in rule to the project's rules as an override, which replaces the built-in rule. */
export function appendOverride(rules: string, id: string, text: string): string {
    const existing = rules.trimEnd();
    return `${existing ? `${existing}\n` : ''}# overrides ${id}\n${text}`;
}

/** The built-in rules turned off or overridden that changed since they were saved. */
export function getChangedBuiltInRules(disabled: readonly string[], rules: string, renamed: RenamedRules): ChangedBuiltInRule[] {
    const changed: ChangedBuiltInRule[] = [];
    for (const savedId of disabled) {
        if (Object.hasOwn(renamed, savedId)) {
            changed.push({ currentId: renamed[savedId] ?? null, kind: 'off', savedId });
        }
    }

    for (const savedId of getOverriddenRuleIds(rules)) {
        if (Object.hasOwn(renamed, savedId)) {
            changed.push({ currentId: renamed[savedId] ?? null, kind: 'override', savedId });
        }
    }

    return changed;
}

/** The ids in the rules' `# overrides <id>` lines, as written. */
export function getOverriddenRuleIds(rules: string): string[] {
    const ids: string[] = [];
    for (const line of rules.split('\n')) {
        const id = OVERRIDES_PATTERN.exec(line)?.[1];
        if (id && !ids.includes(id)) {
            ids.push(id);
        }
    }

    return ids;
}

/** Points an override at a built-in rule's current id, or removes the link when the rule was removed. */
export function replaceOverride(rules: string, savedId: string, currentId: null | string): string {
    return rules
        .split('\n')
        .flatMap((line) => {
            if (OVERRIDES_PATTERN.exec(line)?.[1] !== savedId) {
                return [line];
            }

            return currentId ? [line.replace(savedId, currentId)] : [];
        })
        .join('\n');
}

/** A built-in rule's current id, following changes; null when it was removed. */
export function resolveRuleId(id: string, renamed: RenamedRules): null | string {
    return Object.hasOwn(renamed, id) ? (renamed[id] ?? null) : id;
}
