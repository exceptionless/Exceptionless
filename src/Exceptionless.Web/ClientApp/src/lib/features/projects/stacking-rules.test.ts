import { describe, expect, it } from 'vitest';

import { appendOverride, getChangedBuiltInRules, getOverriddenRuleIds, replaceOverride, resolveRuleId } from './stacking-rules';

describe('stacking rules', () => {
    it('reads only overrides lines, the way the server does', () => {
        // Arrange
        const rules = [
            '# Our EF Core rule',
            '# overrides dotnet/efcore:1a2b',
            'namespace:Microsoft.EntityFrameworkCore -> library',
            '#OVERRIDES   dotnet/polly:3c4d  ',
            '# overrides the retry rules for our client',
            '# overrides dotnet/efcore:1a2b'
        ].join('\n');

        // Act
        const ids = getOverriddenRuleIds(rules);

        // Assert
        expect(ids).toEqual(['dotnet/efcore:1a2b', 'dotnet/polly:3c4d']);
    });

    it('appends an override after the existing rules', () => {
        expect(appendOverride('', 'dotnet/efcore:1a2b', 'type:X -> unwrap')).toBe('# overrides dotnet/efcore:1a2b\ntype:X -> unwrap');
        expect(appendOverride('path:a -> library\n\n', 'dotnet/efcore:1a2b', 'type:X -> unwrap')).toBe(
            'path:a -> library\n# overrides dotnet/efcore:1a2b\ntype:X -> unwrap'
        );
    });

    it('resolves saved ids through renames, and null for removed rules', () => {
        // Arrange
        const renamed = { 'dotnet/efcore:gone': null, 'dotnet/efcore:old': 'dotnet/efcore:new' };

        // Assert
        expect(resolveRuleId('dotnet/efcore:old', renamed)).toBe('dotnet/efcore:new');
        expect(resolveRuleId('dotnet/efcore:gone', renamed)).toBeNull();
        expect(resolveRuleId('dotnet/efcore:current', renamed)).toBe('dotnet/efcore:current');
    });

    it('lists turned off and overridden rules that changed since they were saved', () => {
        // Arrange
        const renamed = { 'dotnet/base:gone': null, 'dotnet/efcore:old': 'dotnet/efcore:new' };

        // Act
        const changed = getChangedBuiltInRules(['dotnet/efcore:old', 'dotnet/polly'], '# overrides dotnet/base:gone\ntype:X -> app', renamed);

        // Assert
        expect(changed).toEqual([
            { currentId: 'dotnet/efcore:new', kind: 'off', savedId: 'dotnet/efcore:old' },
            { currentId: null, kind: 'override', savedId: 'dotnet/base:gone' }
        ]);
    });

    it('points an override at the current id, or drops the link when the rule was removed', () => {
        // Arrange
        const rules = '# overrides dotnet/efcore:old\ntype:X -> unwrap';

        // Assert
        expect(replaceOverride(rules, 'dotnet/efcore:old', 'dotnet/efcore:new')).toBe('# overrides dotnet/efcore:new\ntype:X -> unwrap');
        expect(replaceOverride(rules, 'dotnet/efcore:old', null)).toBe('type:X -> unwrap');
    });
});
