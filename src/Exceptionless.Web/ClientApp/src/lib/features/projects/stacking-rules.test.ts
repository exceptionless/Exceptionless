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
    it('parses and formats id@revision references', () => {
        expect(parseRuleRef('dotnet/aspnet:unwrap-http-unhandled@1a2b3c4d')).toEqual({ id: 'dotnet/aspnet:unwrap-http-unhandled', revision: '1a2b3c4d' });
        expect(parseRuleRef('dotnet/aspnet')).toEqual({ id: 'dotnet/aspnet' });
        expect(formatRuleRef('dotnet/efcore:save', '5e6f7a8b')).toBe('dotnet/efcore:save@5e6f7a8b');
        expect(formatRuleRef('dotnet/efcore')).toBe('dotnet/efcore');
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
        expect(appendRule('', 'type:X -> unwrap')).toBe('type:X -> unwrap');
        expect(appendRule('path:a -> library\n\n', 'type:X -> unwrap', 'Why\nit exists')).toBe('path:a -> library\n\n# Why\n# it exists\ntype:X -> unwrap');
    });

    it('appends an override after the existing rules', () => {
        expect(appendOverride('', 'dotnet/efcore:save@5e6f7a8b', 'type:X -> unwrap')).toBe('# overrides dotnet/efcore:save@5e6f7a8b\ntype:X -> unwrap');
        expect(appendOverride('path:a -> library\n\n', 'dotnet/efcore:save@5e6f7a8b', 'type:X -> unwrap')).toBe(
            'path:a -> library\n\n# overrides dotnet/efcore:save@5e6f7a8b\ntype:X -> unwrap'
        );
    });

    it('resolves saved references through renames, ignoring the revision, and null for removed rules', () => {
        // Arrange
        const renamed = { 'dotnet/efcore:gone': null, 'dotnet/efcore:old': 'dotnet/efcore:new' };

        // Assert
        expect(resolveRuleId('dotnet/efcore:old@1a2b3c4d', renamed)).toBe('dotnet/efcore:new');
        expect(resolveRuleId('dotnet/efcore:gone', renamed)).toBeNull();
        expect(resolveRuleId('dotnet/efcore:current@1a2b3c4d', renamed)).toBe('dotnet/efcore:current');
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
        expect(
            getChangedBuiltInRules(
                ['dotnet/efcore:save@5e6f7a8b', 'dotnet/efcore:save', 'dotnet/efcore'],
                '# overrides dotnet/aspnet:unwrap-http-unhandled\ntype:X -> app',
                {},
                revisions
            )
        ).toEqual([]);
    });

    it('points an override at the current reference, or drops the link when the rule was removed', () => {
        // Arrange
        const rules = '# overrides dotnet/efcore:old@00000000\ntype:X -> unwrap';

        // Assert
        expect(replaceOverride(rules, 'dotnet/efcore:old@00000000', 'dotnet/efcore:save@5e6f7a8b')).toBe(
            '# overrides dotnet/efcore:save@5e6f7a8b\ntype:X -> unwrap'
        );
        expect(replaceOverride(rules, 'dotnet/efcore:old@00000000', null)).toBe('type:X -> unwrap');
    });
});
