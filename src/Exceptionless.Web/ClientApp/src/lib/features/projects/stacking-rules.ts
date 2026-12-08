/** A built-in rule the project turned off or overrides that changed since the project saved it. */
export interface ChangedBuiltInRule {
    /** The rule's id now, or null when it was removed. */
    currentId: null | string;
    /** The reference to save to keep the change, `id@revision`, or null when the rule was removed. */
    currentRef: null | string;
    kind: 'off' | 'override';
    /** The id the project saved. */
    savedId: string;
    /** The reference the project saved, as written: `id@revision`, or a bare id. */
    savedRef: string;
}

/** Built-in rule ids that changed, mapped to the current id, or to null for a removed rule. */
export type RenamedRules = Readonly<Record<string, null | string>>;

/** A saved reference to a built-in rule: an id, and the revision of the rule when the project saved it. */
export interface RuleRef {
    id: string;
    revision?: string;
}

const OVERRIDES_PATTERN = /^\s*#\s*overrides\s+(\S+)\s*$/i;

/** Adds a built-in rule to the project's rules as an override, which replaces the built-in rule. `ref` is `id@revision`. */
export function appendOverride(rules: string, ref: string, text: string): string {
    const existing = rules.trimEnd();
    return `${existing ? `${existing}\n\n` : ''}# overrides ${ref}\n${text}`;
}

/** Adds a rule to the project's rules, with its comment, for the project to edit. The built-in rule keeps applying. */
export function appendRule(rules: string, text: string, comment?: null | string): string {
    const existing = rules.trimEnd();
    const commentLines = comment
        ? comment
              .split('\n')
              .map((line) => `# ${line}`.trimEnd())
              .join('\n') + '\n'
        : '';
    return `${existing ? `${existing}\n\n` : ''}${commentLines}${text}`;
}

/** Formats a saved reference to a built-in rule. */
export function formatRuleRef(id: string, revision?: null | string): string {
    return revision ? `${id}@${revision}` : id;
}

/**
 * The built-in rules turned off or overridden that changed since they were saved: renamed, removed, or with a different revision.
 * A bare id, with no revision, only changes when the rule is renamed or removed. `revisions` maps current rule ids to their revisions.
 */
export function getChangedBuiltInRules(
    disabled: readonly string[],
    rules: string,
    renamed: RenamedRules,
    revisions: ReadonlyMap<string, string> = new Map()
): ChangedBuiltInRule[] {
    const changed: ChangedBuiltInRule[] = [];
    const check = (savedRef: string, kind: 'off' | 'override') => {
        const { id, revision } = parseRuleRef(savedRef);
        if (Object.hasOwn(renamed, id)) {
            const currentId = renamed[id] ?? null;
            changed.push({ currentId, currentRef: currentId ? formatRuleRef(currentId, revisions.get(currentId)) : null, kind, savedId: id, savedRef });
            return;
        }

        const current = revisions.get(id);
        if (revision && current && revision !== current) {
            changed.push({ currentId: id, currentRef: formatRuleRef(id, current), kind, savedId: id, savedRef });
        }
    };

    for (const savedRef of disabled) {
        check(savedRef, 'off');
    }

    for (const savedRef of getOverriddenRuleIds(rules)) {
        check(savedRef, 'override');
    }

    return changed;
}

/** The references in the rules' `# overrides <id>[@revision]` lines, as written. */
export function getOverriddenRuleIds(rules: string): string[] {
    const refs: string[] = [];
    for (const line of rules.split('\n')) {
        const ref = OVERRIDES_PATTERN.exec(line)?.[1];
        if (ref && !refs.includes(ref)) {
            refs.push(ref);
        }
    }

    return refs;
}

/** Splits `id@revision` into its parts. A bare id has no revision. */
export function parseRuleRef(ref: string): RuleRef {
    const at = ref.lastIndexOf('@');
    return at > 0 && at < ref.length - 1 ? { id: ref.slice(0, at), revision: ref.slice(at + 1) } : { id: ref };
}

/** Points an override at a built-in rule's current reference, or removes the link when the rule was removed. */
export function replaceOverride(rules: string, savedRef: string, currentRef: null | string): string {
    return rules
        .split('\n')
        .flatMap((line) => {
            if (OVERRIDES_PATTERN.exec(line)?.[1] !== savedRef) {
                return [line];
            }

            return currentRef ? [line.replace(savedRef, currentRef)] : [];
        })
        .join('\n');
}

/** A saved reference's rule id, following renames and ignoring the revision; null when the rule was removed. */
export function resolveRuleId(ref: string, renamed: RenamedRules): null | string {
    const { id } = parseRuleRef(ref);
    return Object.hasOwn(renamed, id) ? (renamed[id] ?? null) : id;
}
