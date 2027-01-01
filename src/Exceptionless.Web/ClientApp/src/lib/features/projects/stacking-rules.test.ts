import { describe, expect, it } from 'vitest';

import {
    appendOverride,
    appendRule,
    formatRuleRef,
    getChangedBuiltInRules,
    getOverriddenRuleIds,
    parseRuleRef,
    replaceOverride,
    resolveRuleId
} from './stacking-rules';

const revisions = new Map([
    ['dotnet/aspnet:unwrap-http-unhandled', '1a2b3c4d'],
    ['dotnet/efcore:save', '5e6f7a8b']
]);

describe('stacking rules', () => {
    it.each<[string, { id: string; revision?: string }]>([
        ['dotnet/aspnet:unwrap-http-unhandled@1a2b3c4d', { id: 'dotnet/aspnet:unwrap-http-unhandled', revision: '1a2b3c4d' }],
        ['dotnet/aspnet', { id: 'dotnet/aspnet' }]
    ])('parses and formats the reference %s', (ref, expected) => {
        // Arrange
        const { id, revision } = expected;

        // Act
        const parsed = parseRuleRef(ref);
        const formatted = formatRuleRef(id, revision);

        // Assert
        expect(parsed).toEqual(expected);
        expect(formatted).toBe(ref);
    });

    it('reads only overrides lines, with or without a revision, the way the server does', () => {
        // Arrange
        const rules = [
            '# Our EF Core rule',
            '# overrides dotnet/efcore:save@1a2b3c4d',
            'namespace:Microsoft.EntityFrameworkCore -> library',
            '#OVERRIDES   dotnet/polly:retry  ',
            '# overrides the retry rules for our client',
            '# overrides dotnet/efcore:save@1a2b3c4d'
        ].join('\n');

        // Act
        const refs = getOverriddenRuleIds(rules);

        // Assert
        expect(refs).toEqual(['dotnet/efcore:save@1a2b3c4d', 'dotnet/polly:retry']);
    });

    it.each([
        ['to empty rules', '', undefined, 'type:X -> unwrap'],
        ['with its comment after the existing rules', 'path:a -> library\n\n', 'Why\nit exists', 'path:a -> library\n\n# Why\n# it exists\ntype:X -> unwrap']
    ])('appends a rule %s, with no overrides line', (_scenario, rules, comment, expected) => {
        // Arrange
        const text = 'type:X -> unwrap';

        // Act
        const updated = appendRule(rules, text, comment);

        // Assert
        expect(updated).toBe(expected);
    });

    it.each([
        ['to empty rules', '', '# overrides dotnet/efcore:save@5e6f7a8b\ntype:X -> unwrap'],
        ['after the existing rules', 'path:a -> library\n\n', 'path:a -> library\n\n# overrides dotnet/efcore:save@5e6f7a8b\ntype:X -> unwrap']
    ])('appends an override %s', (_scenario, rules, expected) => {
        // Arrange
        const ref = 'dotnet/efcore:save@5e6f7a8b';

        // Act
        const updated = appendOverride(rules, ref, 'type:X -> unwrap');

        // Assert
        expect(updated).toBe(expected);
    });

    it('resolves saved references through renames, ignoring the revision, and null for removed rules', () => {
        // Arrange
        const renamed = { 'dotnet/efcore:gone': null, 'dotnet/efcore:old': 'dotnet/efcore:new' };

        // Act
        const ids = ['dotnet/efcore:old@1a2b3c4d', 'dotnet/efcore:gone', 'dotnet/efcore:current@1a2b3c4d'].map((ref) => resolveRuleId(ref, renamed));

        // Assert
        expect(ids).toEqual(['dotnet/efcore:new', null, 'dotnet/efcore:current']);
    });

    it('lists turned off and overridden rules that were renamed, removed, or have a different revision', () => {
        // Arrange
        const renamed = { 'dotnet/base:gone': null, 'dotnet/efcore:old': 'dotnet/efcore:save' };

        // Act
        const changed = getChangedBuiltInRules(
            ['dotnet/efcore:old@00000000', 'dotnet/aspnet:unwrap-http-unhandled@00000000', 'dotnet/polly'],
            '# overrides dotnet/base:gone@12345678\ntype:X -> app',
            renamed,
            revisions
        );

        // Assert
        expect(changed).toEqual([
            {
                currentId: 'dotnet/efcore:save',
                currentRef: 'dotnet/efcore:save@5e6f7a8b',
                kind: 'off',
                savedId: 'dotnet/efcore:old',
                savedRef: 'dotnet/efcore:old@00000000'
            },
            {
                currentId: 'dotnet/aspnet:unwrap-http-unhandled',
                currentRef: 'dotnet/aspnet:unwrap-http-unhandled@1a2b3c4d',
                kind: 'off',
                savedId: 'dotnet/aspnet:unwrap-http-unhandled',
                savedRef: 'dotnet/aspnet:unwrap-http-unhandled@00000000'
            },
            { currentId: null, currentRef: null, kind: 'override', savedId: 'dotnet/base:gone', savedRef: 'dotnet/base:gone@12345678' }
        ]);
    });

    it('does not flag references whose revision matches, or bare ids that were not renamed', () => {
        // Arrange
        const disabled = ['dotnet/efcore:save@5e6f7a8b', 'dotnet/efcore:save', 'dotnet/efcore'];
        const rules = '# overrides dotnet/aspnet:unwrap-http-unhandled\ntype:X -> app';

        // Act
        const changed = getChangedBuiltInRules(disabled, rules, {}, revisions);

        // Assert
        expect(changed).toEqual([]);
    });

    it.each([
        ['points an override at the current reference', 'dotnet/efcore:save@5e6f7a8b', '# overrides dotnet/efcore:save@5e6f7a8b\ntype:X -> unwrap'],
        ['drops the override link when the rule was removed', null, 'type:X -> unwrap']
    ])('%s', (_scenario, currentRef, expected) => {
        // Arrange
        const rules = '# overrides dotnet/efcore:old@00000000\ntype:X -> unwrap';

        // Act
        const updated = replaceOverride(rules, 'dotnet/efcore:old@00000000', currentRef);

        // Assert
        expect(updated).toBe(expected);
    });
});
