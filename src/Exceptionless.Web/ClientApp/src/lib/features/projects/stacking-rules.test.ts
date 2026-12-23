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
    it.each([
        ['dotnet/aspnet:unwrap-http-unhandled@1a2b3c4d', { id: 'dotnet/aspnet:unwrap-http-unhandled', revision: '1a2b3c4d' }],
        ['dotnet/aspnet', { id: 'dotnet/aspnet' }]
    ])('parses and formats the reference %s', (ref, expected) => {
        // Act
        const parsed = parseRuleRef(ref);
        const formatted = formatRuleRef(parsed.id, parsed.revision);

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

    it('appends a rule with its comment and no overrides line', () => {
        // Act
        const first = appendRule('', 'type:X -> unwrap');
        const next = appendRule('path:a -> library\n\n', 'type:X -> unwrap', 'Why\nit exists');

        // Assert
        expect(first).toBe('type:X -> unwrap');
        expect(next).toBe('path:a -> library\n\n# Why\n# it exists\ntype:X -> unwrap');
    });

    it('appends an override after the existing rules', () => {
        // Act
        const first = appendOverride('', 'dotnet/efcore:save@5e6f7a8b', 'type:X -> unwrap');
        const next = appendOverride('path:a -> library\n\n', 'dotnet/efcore:save@5e6f7a8b', 'type:X -> unwrap');

        // Assert
        expect(first).toBe('# overrides dotnet/efcore:save@5e6f7a8b\ntype:X -> unwrap');
        expect(next).toBe('path:a -> library\n\n# overrides dotnet/efcore:save@5e6f7a8b\ntype:X -> unwrap');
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
        // Act
        const changed = getChangedBuiltInRules(
            ['dotnet/efcore:save@5e6f7a8b', 'dotnet/efcore:save', 'dotnet/efcore'],
            '# overrides dotnet/aspnet:unwrap-http-unhandled\ntype:X -> app',
            {},
            revisions
        );

        // Assert
        expect(changed).toEqual([]);
    });

    it('points an override at the current reference, or drops the link when the rule was removed', () => {
        // Arrange
        const rules = '# overrides dotnet/efcore:old@00000000\ntype:X -> unwrap';

        // Act
        const updated = replaceOverride(rules, 'dotnet/efcore:old@00000000', 'dotnet/efcore:save@5e6f7a8b');
        const unlinked = replaceOverride(rules, 'dotnet/efcore:old@00000000', null);

        // Assert
        expect(updated).toBe('# overrides dotnet/efcore:save@5e6f7a8b\ntype:X -> unwrap');
        expect(unlinked).toBe('type:X -> unwrap');
    });
});
