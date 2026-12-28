import { describe, expect, it } from 'vitest';

import {
    applyTimeFilter,
    deserializeFilters,
    filterChanged,
    getTimeFilter,
    mergeFilterOverrides,
    quoteIfSpecialCharacters,
    serializeFilters,
    shouldRefreshPersistentEventRemoval,
    toFilter,
    toFilterFromSerializedFilters
} from './helpers.svelte';
import {
    BooleanFilter,
    DateFilter,
    KeywordFilter,
    LevelFilter,
    NumberFilter,
    ProjectFilter,
    ReferenceFilter,
    SessionFilter,
    StatusFilter,
    StringFilter,
    TagFilter,
    TypeFilter,
    VersionFilter
} from './models.svelte';

describe('helpers.svelte', () => {
    it('quoteIfSpecialCharacters handles tabs and newlines', () => {
        expect(quoteIfSpecialCharacters('foo\tbar')).toBe('"foo\tbar"');
        expect(quoteIfSpecialCharacters('foo\nbar')).toBe('"foo\nbar"');
    });

    it('quoteIfSpecialCharacters handles empty string and undefined/null', () => {
        expect(quoteIfSpecialCharacters('')).toBe('');
        expect(quoteIfSpecialCharacters(undefined)).toBeUndefined();
        expect(quoteIfSpecialCharacters(null)).toBeNull();
    });

    it('quoteIfSpecialCharacters quotes strings with multiple spaces', () => {
        expect(quoteIfSpecialCharacters('foo  bar')).toBe('"foo  bar"');
    });

    it('quoteIfSpecialCharacters quotes strings with leading and trailing spaces', () => {
        expect(quoteIfSpecialCharacters(' foo bar ')).toBe('"foo bar"');
    });

    it('quoteIfSpecialCharacters does not alter already quoted strings', () => {
        expect(quoteIfSpecialCharacters('"foo bar"')).toBe('"foo bar"');
    });

    it('quoteIfSpecialCharacters handles strings with only spaces', () => {
        expect(quoteIfSpecialCharacters(' ')).toBe('');
    });

    it('quoteIfSpecialCharacters handles strings with unicode characters', () => {
        expect(quoteIfSpecialCharacters('фывапр')).toBe('фывапр'); // unicode is not special
    });

    it('quoteIfSpecialCharacters handles strings with emojis', () => {
        expect(quoteIfSpecialCharacters('foo😊bar')).toBe('foo😊bar'); // emoji is not special
    });

    it('quoteIfSpecialCharacters quotes all Lucene special characters', () => {
        const luceneSpecials = ['+', '-', '&&', '||', '!', '(', ')', '{', '}', '[', ']', '^', '"', '~', '*', '?', ':', '\\', '/'];

        for (const char of luceneSpecials) {
            expect(quoteIfSpecialCharacters(char)).toBe(`"${char}"`);
            expect(quoteIfSpecialCharacters(`foo${char}bar`)).toBe(`"foo${char}bar"`);
        }
    });
});

describe('TagFilter', () => {
    it('quotes tag values with spaces', () => {
        const filters = [new TagFilter(['First Chance'] as never[])];

        expect(toFilter(filters)).toBe('tag:"First Chance"');
    });

    it('quotes multiple tag values with spaces', () => {
        const filters = [new TagFilter(['First Chance', 'Second Chance'] as never[])];

        expect(toFilter(filters)).toBe('(tag:"First Chance" OR tag:"Second Chance")');
    });
});

describe('toFilter', () => {
    it('groups a raw OR filter so rearranging chips keeps its meaning', () => {
        // Arrange
        const raw = new KeywordFilter('reference:a OR reference:b');
        const tag = new TagFilter(['production'] as never[]);

        // Act
        const before = toFilter([raw, tag]);
        const after = toFilter([tag, raw]);

        // Assert
        expect(before).toBe('(reference:a OR reference:b) tag:production');
        expect(after).toBe('tag:production (reference:a OR reference:b)');
    });

    it('leaves a lone, grouped, or quoted OR raw filter unchanged', () => {
        // Arrange
        const tag = new TagFilter(['production'] as never[]);

        // Act
        const alone = toFilter([new KeywordFilter('status:open OR status:regressed')]);
        const grouped = toFilter([new KeywordFilter('(status:open OR status:regressed)'), tag]);
        const quoted = toFilter([new KeywordFilter('message:"this OR that"'), tag]);
        const split = toFilter([new KeywordFilter('(a) OR (b)'), tag]);

        // Assert
        expect(alone).toBe('status:open OR status:regressed');
        expect(grouped).toBe('(status:open OR status:regressed) tag:production');
        expect(quoted).toBe('message:"this OR that" tag:production');
        expect(split).toBe('((a) OR (b)) tag:production');
    });
});

describe('applyTimeFilter', () => {
    it('removes an existing date filter when time is explicitly empty', () => {
        // Arrange
        const filters = [new DateFilter('date', '[now-7d TO now]'), new StringFilter('stack', 'stack-1')];

        // Act
        const result = applyTimeFilter(filters, null);

        // Assert
        expect(result.map((filter) => filter.key)).toEqual(['string-stack']);
    });

    it('updates the time range where it already is', () => {
        // Arrange
        const filters = [new StatusFilter(['open'] as never[]), new DateFilter('date', '[now-7d TO now]'), new ProjectFilter(['project-1'])];

        // Act
        const result = applyTimeFilter(filters, '[now-30d TO now]');

        // Assert
        expect(result.map((filter) => filter.key)).toEqual(['status', 'date-date', 'project']);
        expect((result[1] as DateFilter).value).toBe('[now-30d TO now]');
    });

    it('adds a missing time range right after the project', () => {
        // Arrange
        const filters = [new StatusFilter(['open'] as never[]), new ProjectFilter(['project-1']), new TagFilter(['tag'] as never[])];

        // Act
        const result = applyTimeFilter(filters, '[now-7d TO now]');

        // Assert
        expect(result.map((filter) => filter.key)).toEqual(['status', 'project', 'date-date', 'tag']);
    });

    it('adds a missing time range first when there is no project', () => {
        // Arrange
        const filters = [new StatusFilter(['open'] as never[])];

        // Act
        const result = applyTimeFilter(filters, '[now-7d TO now]');

        // Assert
        expect(result.map((filter) => filter.key)).toEqual(['date-date', 'status']);
    });
});

describe('getTimeFilter', () => {
    it('finds the time range even when another date filter comes first', () => {
        // Arrange
        const fixedOn = new DateFilter('fixedon', '[now-1d TO now]');
        const time = new DateFilter('date', '[now-7d TO now]');

        // Act
        const result = getTimeFilter([fixedOn, time]);

        // Assert
        expect(result).toBe(time);
    });
});

describe('mergeFilterOverrides', () => {
    it('replaces overridden filters in place and appends new ones', () => {
        // Arrange
        const base = [new ProjectFilter(['a']), new DateFilter('date', '[now-7d TO now]'), new StatusFilter(['open'] as never[])];
        const overrides = [new TagFilter(['tag'] as never[]), new ProjectFilter(['b'])];

        // Act
        const result = mergeFilterOverrides(base, overrides, ['project', 'tag']);

        // Assert
        expect(result.map((filter) => filter.key)).toEqual(['project', 'date-date', 'status', 'tag']);
        expect((result[0] as ProjectFilter).value).toEqual(['b']);
    });

    it('keeps raw filters that share a key in their separate slots', () => {
        // Arrange
        const base = [new KeywordFilter('error.type:A'), new ProjectFilter(['a']), new KeywordFilter('error.type:B')];
        const overrides = [new KeywordFilter('error.type:B'), new KeywordFilter('error.type:A')];

        // Act
        const result = mergeFilterOverrides(base, overrides, ['keyword']);

        // Assert
        expect(result.map((filter) => filter.toFilter())).toEqual(['error.type:A', base[1]!.toFilter(), 'error.type:B']);
    });

    it('keeps an unchanged raw filter in its slot when an earlier one was edited', () => {
        // Arrange
        const base = [new KeywordFilter('error.type:A'), new ProjectFilter(['a']), new KeywordFilter('error.type:B')];
        const overrides = [new KeywordFilter('error.type:B'), new KeywordFilter('error.type:C')];

        // Act
        const result = mergeFilterOverrides(base, overrides, ['keyword']);

        // Assert
        expect(result.map((filter) => filter.toFilter())).toEqual(['error.type:C', base[1]!.toFilter(), 'error.type:B']);
    });

    it("puts extra same-key overrides after that key's last slot", () => {
        // Arrange
        const base = [new KeywordFilter('error.type:A'), new ProjectFilter(['a']), new StatusFilter(['open'] as never[])];
        const overrides = [new KeywordFilter('error.type:A'), new KeywordFilter('error.type:C')];

        // Act
        const result = mergeFilterOverrides(base, overrides, ['keyword']);

        // Assert
        expect(result.map((filter) => filter.key)).toEqual(['keyword', 'keyword', 'project', 'status']);
        expect((result[1] as KeywordFilter).value).toBe('error.type:C');
    });

    it('drops override keys that have no replacement', () => {
        // Arrange
        const base = [new ProjectFilter(['a']), new StatusFilter(['open'] as never[])];

        // Act
        const result = mergeFilterOverrides(base, [], ['status']);

        // Assert
        expect(result.map((filter) => filter.key)).toEqual(['project']);
    });
});

describe('filterChanged', () => {
    it('merges duplicate multi-value filters by key', () => {
        // Arrange
        const existing = new StatusFilter(['open'] as never[]);
        const added = new StatusFilter(['regressed'] as never[]);

        // Act
        const result = filterChanged([existing], added);

        // Assert
        expect(result).toHaveLength(1);
        expect(result[0]).toBeInstanceOf(StatusFilter);
        expect((result[0] as StatusFilter).value).toEqual(['open', 'regressed']);
    });

    it('replaces duplicate scalar filters by key', () => {
        // Arrange
        const existing = new ReferenceFilter('ref-1');
        const added = new ReferenceFilter('ref-2');

        // Act
        const result = filterChanged([existing], added);

        // Assert
        expect(result).toHaveLength(1);
        expect(result[0]).toBeInstanceOf(ReferenceFilter);
        expect((result[0] as ReferenceFilter).value).toBe('ref-2');
    });

    it('deduplicates hidden filters by key', () => {
        // Arrange
        const existing = new BooleanFilter('bot', true);
        existing.hidden = true;
        const added = new BooleanFilter('bot');

        // Act
        const result = filterChanged([existing], added);

        // Assert
        expect(result).toHaveLength(1);
        expect(result[0]).toBeInstanceOf(BooleanFilter);
        expect((result[0] as BooleanFilter).value).toBe(true);
        expect(result[0]?.hidden).toBe(false);
    });
});

describe('shouldRefreshPersistentEventRemoval', () => {
    it('refreshes after removing a visible row even when the message does not match the current filter', () => {
        const filters = [new ProjectFilter(['project-1'])];

        expect(shouldRefreshPersistentEventRemoval(true, filters, 'project:project-1', undefined, 'project-2')).toBe(true);
    });

    it('refreshes an off-page result when the removal matches the current filter', () => {
        const filters = [new ProjectFilter(['project-1'])];

        expect(shouldRefreshPersistentEventRemoval(false, filters, 'project:project-1', undefined, 'project-1')).toBe(true);
    });

    it('ignores an off-page removal that does not match the current filter', () => {
        const filters = [new ProjectFilter(['project-1'])];

        expect(shouldRefreshPersistentEventRemoval(false, filters, 'project:project-1', undefined, 'project-2')).toBe(false);
    });
});

describe('serializeFilters', () => {
    it('serializes an empty array', () => {
        expect(serializeFilters([])).toBe('[]');
    });

    it('serializes a BooleanFilter with term and value', () => {
        const filters = [new BooleanFilter('is_fixed', true)];
        const result = JSON.parse(serializeFilters(filters));

        expect(result).toHaveLength(1);
        expect(result[0]).toEqual({ term: 'is_fixed', type: 'boolean', value: true });
    });

    it('serializes a DateFilter with term and string value', () => {
        const filters = [new DateFilter('date', '2024-01-01')];
        const result = JSON.parse(serializeFilters(filters));

        expect(result[0]).toEqual({ term: 'date', type: 'date', value: '2024-01-01' });
    });

    it('serializes a KeywordFilter with value', () => {
        const filters = [new KeywordFilter('status:open')];
        const result = JSON.parse(serializeFilters(filters));

        expect(result[0]).toEqual({ type: 'keyword', value: 'status:open' });
    });

    it('serializes a LevelFilter with multiple values', () => {
        const filters = [new LevelFilter(['Error', 'Fatal'] as never[])];
        const result = JSON.parse(serializeFilters(filters));

        expect(result[0]).toEqual({ type: 'level', value: ['Error', 'Fatal'] });
    });

    it('serializes a NumberFilter with term and value', () => {
        const filters = [new NumberFilter('value', 42)];
        const result = JSON.parse(serializeFilters(filters));

        expect(result[0]).toEqual({ term: 'value', type: 'number', value: 42 });
    });

    it('serializes a ProjectFilter with multiple values', () => {
        const filters = [new ProjectFilter(['proj1', 'proj2'])];
        const result = JSON.parse(serializeFilters(filters));

        expect(result[0]).toEqual({ type: 'project', value: ['proj1', 'proj2'] });
    });

    it('serializes hidden filters when hidden is true', () => {
        const filter = new ProjectFilter(['proj1']);
        filter.hidden = true;
        const result = JSON.parse(serializeFilters([filter]));

        expect(result[0]).toEqual({ hidden: true, type: 'project', value: ['proj1'] });
    });

    it('serializes a ReferenceFilter with value', () => {
        const filters = [new ReferenceFilter('ref-123')];
        const result = JSON.parse(serializeFilters(filters));

        expect(result[0]).toEqual({ type: 'reference', value: 'ref-123' });
    });

    it('serializes a SessionFilter with value', () => {
        const filters = [new SessionFilter('session-abc')];
        const result = JSON.parse(serializeFilters(filters));

        expect(result[0]).toEqual({ type: 'session', value: 'session-abc' });
    });

    it('serializes a StatusFilter with multiple values', () => {
        const filters = [new StatusFilter(['open', 'regressed'] as never[])];
        const result = JSON.parse(serializeFilters(filters));

        expect(result[0]).toEqual({ type: 'status', value: ['open', 'regressed'] });
    });

    it('serializes a StringFilter with term and value', () => {
        const filters = [new StringFilter('error.message', 'null ref')];
        const result = JSON.parse(serializeFilters(filters));

        expect(result[0]).toEqual({ term: 'error.message', type: 'string', value: 'null ref' });
    });

    it('serializes a TagFilter with values', () => {
        const filters = [new TagFilter(['error', 'log'] as never[])];
        const result = JSON.parse(serializeFilters(filters));

        expect(result[0]).toEqual({ type: 'tag', value: ['error', 'log'] });
    });

    it('serializes a TypeFilter with values', () => {
        const filters = [new TypeFilter(['error', 'log'] as never[])];
        const result = JSON.parse(serializeFilters(filters));

        expect(result[0]).toEqual({ type: 'type', value: ['error', 'log'] });
    });

    it('serializes a VersionFilter with term and value', () => {
        const filters = [new VersionFilter('version', '1.2.3')];
        const result = JSON.parse(serializeFilters(filters));

        expect(result[0]).toEqual({ term: 'version', type: 'version', value: '1.2.3' });
    });

    it('serializes filters without optional term or value', () => {
        const filters = [new BooleanFilter()];
        const result = JSON.parse(serializeFilters(filters));

        expect(result[0]).toEqual({ type: 'boolean' });
    });

    it('serializes multiple filters', () => {
        const filters = [new KeywordFilter('error'), new StatusFilter(['open'] as never[]), new BooleanFilter('is_fixed', false)];
        const result = JSON.parse(serializeFilters(filters));

        expect(result).toHaveLength(3);
        expect(result[0].type).toBe('keyword');
        expect(result[1].type).toBe('status');
        expect(result[2].type).toBe('boolean');
    });
});

describe('toFilterFromSerializedFilters', () => {
    it('derives the filter expression from serialized filter controls', () => {
        // Arrange
        const serialized = serializeFilters([new DateFilter('date', '[now-7d TO now]'), new StringFilter('stack', 'stack-1')]);

        // Act
        const result = toFilterFromSerializedFilters(serialized);

        // Assert
        expect(result).toBe('stack:"stack-1"');
    });

    it('returns null when serialized filters contain only date controls', () => {
        // Arrange
        const serialized = serializeFilters([new DateFilter('date', '[now-7d TO now]')]);

        // Act
        const result = toFilterFromSerializedFilters(serialized);

        // Assert
        expect(result).toBeNull();
    });
});

describe('deserializeFilters', () => {
    it('deserializes an empty array', () => {
        expect(deserializeFilters('[]')).toEqual([]);
    });

    it('deserializes a BooleanFilter', () => {
        const filters = deserializeFilters('[{"type":"boolean","term":"is_fixed","value":true}]');

        expect(filters).toHaveLength(1);
        expect(filters[0]).toBeInstanceOf(BooleanFilter);
        expect((filters[0] as BooleanFilter).term).toBe('is_fixed');
        expect((filters[0] as BooleanFilter).value).toBe(true);
    });

    it('deserializes a DateFilter', () => {
        const filters = deserializeFilters('[{"type":"date","term":"date","value":"2024-01-01"}]');

        expect(filters).toHaveLength(1);
        expect(filters[0]).toBeInstanceOf(DateFilter);
        expect((filters[0] as DateFilter).term).toBe('date');
        expect((filters[0] as DateFilter).value).toBe('2024-01-01');
    });

    it('deserializes a KeywordFilter', () => {
        const filters = deserializeFilters('[{"type":"keyword","value":"status:open"}]');

        expect(filters).toHaveLength(1);
        expect(filters[0]).toBeInstanceOf(KeywordFilter);
        expect((filters[0] as KeywordFilter).value).toBe('status:open');
    });

    it('deserializes a LevelFilter', () => {
        const filters = deserializeFilters('[{"type":"level","value":["Error","Fatal"]}]');

        expect(filters).toHaveLength(1);
        expect(filters[0]).toBeInstanceOf(LevelFilter);
        expect((filters[0] as LevelFilter).value).toEqual(['Error', 'Fatal']);
    });

    it('deserializes a NumberFilter', () => {
        const filters = deserializeFilters('[{"type":"number","term":"value","value":42}]');

        expect(filters).toHaveLength(1);
        expect(filters[0]).toBeInstanceOf(NumberFilter);
        expect((filters[0] as NumberFilter).term).toBe('value');
        expect((filters[0] as NumberFilter).value).toBe(42);
    });

    it('deserializes a ProjectFilter', () => {
        const filters = deserializeFilters('[{"type":"project","value":["p1","p2"]}]');

        expect(filters).toHaveLength(1);
        expect(filters[0]).toBeInstanceOf(ProjectFilter);
        expect((filters[0] as ProjectFilter).value).toEqual(['p1', 'p2']);
    });

    it('deserializes hidden filters', () => {
        const filters = deserializeFilters('[{"type":"project","value":["p1"],"hidden":true}]');

        expect(filters).toHaveLength(1);
        expect(filters[0]).toBeInstanceOf(ProjectFilter);
        expect(filters[0]?.hidden).toBe(true);
    });

    it('deserializes a ReferenceFilter', () => {
        const filters = deserializeFilters('[{"type":"reference","value":"ref-123"}]');

        expect(filters).toHaveLength(1);
        expect(filters[0]).toBeInstanceOf(ReferenceFilter);
        expect((filters[0] as ReferenceFilter).value).toBe('ref-123');
    });

    it('deserializes a SessionFilter', () => {
        const filters = deserializeFilters('[{"type":"session","value":"session-abc"}]');

        expect(filters).toHaveLength(1);
        expect(filters[0]).toBeInstanceOf(SessionFilter);
        expect((filters[0] as SessionFilter).value).toBe('session-abc');
    });

    it('deserializes a StatusFilter', () => {
        const filters = deserializeFilters('[{"type":"status","value":["open","regressed"]}]');

        expect(filters).toHaveLength(1);
        expect(filters[0]).toBeInstanceOf(StatusFilter);
        expect((filters[0] as StatusFilter).value).toEqual(['open', 'regressed']);
    });

    it('deserializes a StringFilter', () => {
        const filters = deserializeFilters('[{"type":"string","term":"error.message","value":"null ref"}]');

        expect(filters).toHaveLength(1);
        expect(filters[0]).toBeInstanceOf(StringFilter);
        expect((filters[0] as StringFilter).term).toBe('error.message');
        expect((filters[0] as StringFilter).value).toBe('null ref');
    });

    it('deserializes a TagFilter', () => {
        const filters = deserializeFilters('[{"type":"tag","value":["error","log"]}]');

        expect(filters).toHaveLength(1);
        expect(filters[0]).toBeInstanceOf(TagFilter);
        expect((filters[0] as TagFilter).value).toEqual(['error', 'log']);
    });

    it('deserializes a TypeFilter', () => {
        const filters = deserializeFilters('[{"type":"type","value":["error","log"]}]');

        expect(filters).toHaveLength(1);
        expect(filters[0]).toBeInstanceOf(TypeFilter);
        expect((filters[0] as TypeFilter).value).toEqual(['error', 'log']);
    });

    it('deserializes a VersionFilter', () => {
        const filters = deserializeFilters('[{"type":"version","term":"version","value":"1.2.3"}]');

        expect(filters).toHaveLength(1);
        expect(filters[0]).toBeInstanceOf(VersionFilter);
        expect((filters[0] as VersionFilter).term).toBe('version');
        expect((filters[0] as VersionFilter).value).toBe('1.2.3');
    });

    it('skips unknown filter types', () => {
        const filters = deserializeFilters('[{"type":"unknown","value":"test"},{"type":"keyword","value":"valid"}]');

        expect(filters).toHaveLength(1);
        expect(filters[0]).toBeInstanceOf(KeywordFilter);
    });
});

describe('round-trip serialization', () => {
    it('round-trips hidden state without changing filter output', () => {
        const projectFilter = new ProjectFilter(['proj1']);
        projectFilter.hidden = true;
        const originalFilterString = toFilter([projectFilter]);

        const result = deserializeFilters(serializeFilters([projectFilter]));

        expect(result).toHaveLength(1);
        expect(result[0]).toBeInstanceOf(ProjectFilter);
        expect(result[0]?.hidden).toBe(true);
        expect(toFilter(result)).toBe(originalFilterString);
    });

    it('round-trips a BooleanFilter', () => {
        const original = [new BooleanFilter('is_fixed', true)];
        const result = deserializeFilters(serializeFilters(original));

        expect(result).toHaveLength(1);
        expect(result[0]).toBeInstanceOf(BooleanFilter);
        expect((result[0] as BooleanFilter).term).toBe('is_fixed');
        expect((result[0] as BooleanFilter).value).toBe(true);
    });

    it('round-trips a DateFilter with string value', () => {
        const original = [new DateFilter('created_utc', '2024-06-15T00:00:00Z')];
        const result = deserializeFilters(serializeFilters(original));

        expect(result).toHaveLength(1);
        expect((result[0] as DateFilter).term).toBe('created_utc');
        expect((result[0] as DateFilter).value).toBe('2024-06-15T00:00:00Z');
    });

    it('round-trips a KeywordFilter', () => {
        const original = [new KeywordFilter('status:open OR status:regressed')];
        const result = deserializeFilters(serializeFilters(original));

        expect(result).toHaveLength(1);
        expect((result[0] as KeywordFilter).value).toBe('status:open OR status:regressed');
    });

    it('round-trips a LevelFilter with multiple levels', () => {
        const original = [new LevelFilter(['Error', 'Warning', 'Fatal'] as never[])];
        const result = deserializeFilters(serializeFilters(original));

        expect(result).toHaveLength(1);
        expect((result[0] as LevelFilter).value).toEqual(['Error', 'Warning', 'Fatal']);
    });

    it('round-trips a NumberFilter', () => {
        const original = [new NumberFilter('count', 99)];
        const result = deserializeFilters(serializeFilters(original));

        expect(result).toHaveLength(1);
        expect((result[0] as NumberFilter).term).toBe('count');
        expect((result[0] as NumberFilter).value).toBe(99);
    });

    it('round-trips a ProjectFilter', () => {
        const original = [new ProjectFilter(['abc123', 'def456'])];
        const result = deserializeFilters(serializeFilters(original));

        expect(result).toHaveLength(1);
        expect((result[0] as ProjectFilter).value).toEqual(['abc123', 'def456']);
    });

    it('round-trips a ReferenceFilter', () => {
        const original = [new ReferenceFilter('ref-xyz')];
        const result = deserializeFilters(serializeFilters(original));

        expect(result).toHaveLength(1);
        expect((result[0] as ReferenceFilter).value).toBe('ref-xyz');
    });

    it('round-trips a SessionFilter', () => {
        const original = [new SessionFilter('sess-001')];
        const result = deserializeFilters(serializeFilters(original));

        expect(result).toHaveLength(1);
        expect((result[0] as SessionFilter).value).toBe('sess-001');
    });

    it('round-trips a StatusFilter', () => {
        const original = [new StatusFilter(['open', 'regressed'] as never[])];
        const result = deserializeFilters(serializeFilters(original));

        expect(result).toHaveLength(1);
        expect((result[0] as StatusFilter).value).toEqual(['open', 'regressed']);
    });

    it('round-trips a StringFilter', () => {
        const original = [new StringFilter('error.type', 'NullReferenceException')];
        const result = deserializeFilters(serializeFilters(original));

        expect(result).toHaveLength(1);
        expect((result[0] as StringFilter).term).toBe('error.type');
        expect((result[0] as StringFilter).value).toBe('NullReferenceException');
    });

    it('round-trips a TagFilter', () => {
        const original = [new TagFilter(['Critical', 'UI'] as never[])];
        const result = deserializeFilters(serializeFilters(original));

        expect(result).toHaveLength(1);
        expect((result[0] as TagFilter).value).toEqual(['Critical', 'UI']);
    });

    it('round-trips a TypeFilter', () => {
        const original = [new TypeFilter(['error', 'session'] as never[])];
        const result = deserializeFilters(serializeFilters(original));

        expect(result).toHaveLength(1);
        expect((result[0] as TypeFilter).value).toEqual(['error', 'session']);
    });

    it('round-trips a VersionFilter', () => {
        const original = [new VersionFilter('version', '2.0.0-beta')];
        const result = deserializeFilters(serializeFilters(original));

        expect(result).toHaveLength(1);
        expect((result[0] as VersionFilter).term).toBe('version');
        expect((result[0] as VersionFilter).value).toBe('2.0.0-beta');
    });

    it('round-trips a complex mix of filters', () => {
        const original = [
            new KeywordFilter('error'),
            new StatusFilter(['open'] as never[]),
            new BooleanFilter('is_fixed', false),
            new NumberFilter('value', 10),
            new StringFilter('error.message', 'Connection timeout'),
            new ProjectFilter(['proj-a']),
            new VersionFilter('version', '3.1.0')
        ];
        const result = deserializeFilters(serializeFilters(original));

        expect(result).toHaveLength(7);
        expect(result[0]).toBeInstanceOf(KeywordFilter);
        expect(result[1]).toBeInstanceOf(StatusFilter);
        expect(result[2]).toBeInstanceOf(BooleanFilter);
        expect(result[3]).toBeInstanceOf(NumberFilter);
        expect(result[4]).toBeInstanceOf(StringFilter);
        expect(result[5]).toBeInstanceOf(ProjectFilter);
        expect(result[6]).toBeInstanceOf(VersionFilter);
    });

    it('round-trips filters with undefined values', () => {
        const original = [new BooleanFilter('is_fixed'), new StringFilter('term')];
        const result = deserializeFilters(serializeFilters(original));

        expect(result).toHaveLength(2);
        expect((result[0] as BooleanFilter).term).toBe('is_fixed');
        expect((result[0] as BooleanFilter).value).toBeUndefined();
        expect((result[1] as StringFilter).term).toBe('term');
        expect((result[1] as StringFilter).value).toBeUndefined();
    });
});

describe('defensive deserialization', () => {
    it('returns empty array for invalid JSON', () => {
        expect(deserializeFilters('not json')).toEqual([]);
    });

    it('returns empty array for null input', () => {
        expect(deserializeFilters(null as unknown as string)).toEqual([]);
    });

    it('returns empty array for undefined input', () => {
        expect(deserializeFilters(undefined as unknown as string)).toEqual([]);
    });

    it('returns empty array for empty string', () => {
        expect(deserializeFilters('')).toEqual([]);
    });

    it('returns empty array for JSON object (not array)', () => {
        expect(deserializeFilters('{"type":"keyword","value":"test"}')).toEqual([]);
    });

    it('returns empty array for JSON number', () => {
        expect(deserializeFilters('42')).toEqual([]);
    });

    it('handles missing type field gracefully', () => {
        const result = deserializeFilters('[{"value":"test"}]');

        expect(result).toEqual([]);
    });

    it('handles missing value field gracefully', () => {
        const result = deserializeFilters('[{"type":"keyword"}]');

        expect(result).toHaveLength(1);
        expect(result[0]).toBeInstanceOf(KeywordFilter);
    });

    it('handles XSS payload in value without crashing', () => {
        const xss = '<script>alert(1)</script>';
        const result = deserializeFilters(JSON.stringify([{ type: 'keyword', value: xss }]));

        expect(result).toHaveLength(1);
        expect((result[0] as KeywordFilter).value).toBe(xss);
    });
});
