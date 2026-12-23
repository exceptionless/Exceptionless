import { describe, expect, it } from 'vitest';

import type { ViewProject } from '#features/projects/models.ts';

import type { IPersistentEventData, PersistentEvent } from './models';

import { getAllErrors, getErrorData, getErrorInfoStackTrace, getExtendedDataItems } from './persistent-event';

function createEvent(data: IPersistentEventData): PersistentEvent {
    return {
        created_utc: '2026-06-04T00:00:00Z',
        data,
        date: '2026-06-04T00:00:00Z',
        id: '507f1f77bcf86cd799439011',
        is_first_occurrence: false,
        organization_id: '507f1f77bcf86cd799439012',
        project_id: '507f1f77bcf86cd799439013',
        stack_id: '507f1f77bcf86cd799439014'
    };
}

describe('getErrorData', () => {
    it('decodes JSON-encoded exception extended data before rendering it', () => {
        const event = createEvent({
            '@error': {
                data: {
                    '@ext': '{"ErrorCode":-2147467259,"ObjectName":"System.Net.Sockets.NetworkStream"}'
                },
                message: 'The operation failed.',
                type: 'System.Runtime.InteropServices.COMException'
            }
        });

        expect(getErrorData(event)).toEqual([
            {
                data: {
                    ErrorCode: -2147467259,
                    ObjectName: 'System.Net.Sockets.NetworkStream'
                },
                message: 'The operation failed.',
                type: 'System.Runtime.InteropServices.COMException'
            }
        ]);
    });

    it('preserves structured extended data and regular exception data', () => {
        const event = createEvent({
            '@simple_error': {
                data: {
                    '@ext': {
                        ErrorCode: 42
                    },
                    source: 'worker'
                },
                message: 'The operation failed.',
                type: 'TestException'
            }
        });

        expect(getErrorData(event)[0]?.data).toEqual({
            ErrorCode: 42,
            source: 'worker'
        });
    });

    it('preserves malformed encoded extended data without enumerating its characters', () => {
        const event = createEvent({
            '@error': {
                data: {
                    '@ext': '{invalid'
                },
                type: 'TestException'
            }
        });

        expect(getErrorData(event)[0]?.data).toEqual({
            '@ext': '{invalid'
        });
    });
});

describe('getExtendedDataItems', () => {
    it('orders promoted extended data by the project promoted tab order', () => {
        // Arrange
        const event = createEvent({
            alpha: 'Alpha',
            beta: 'Beta',
            gamma: 'Gamma'
        });
        const project = {
            promoted_tabs: ['gamma', 'alpha']
        } as ViewProject;

        // Act
        const items = getExtendedDataItems(event, project);

        // Assert
        expect(items.map((item) => item.title)).toEqual(['gamma', 'alpha', 'beta']);
        expect(items.map((item) => item.promoted)).toEqual([true, true, false]);
    });
});

describe('aggregate errors', () => {
    it('flattens the inner chain and aggregate children depth first per level', () => {
        // Arrange
        const error = {
            inner: { type: 'Inner' },
            inner_errors: [{ inner_errors: [{ type: 'Grandchild' }], type: 'Child' }],
            type: 'Root'
        };

        // Act
        const types = getAllErrors(error).map((e) => e.type);

        // Assert
        expect(types).toEqual(['Root', 'Child', 'Grandchild', 'Inner']);
    });

    it('collects extended data from aggregate children', () => {
        // Arrange
        const event = createEvent({
            '@error': { inner_errors: [{ data: { source: 'child' }, type: 'Child' }], type: 'Root' }
        });

        // Act
        const data = getErrorData(event);

        // Assert
        expect(data).toHaveLength(1);
        expect(data[0]?.type).toBe('Child');
    });

    it('includes raw stack traces and children in the copied stack trace', () => {
        // Arrange
        const error = {
            inner_errors: [{ message: 'child failed', raw_stack_trace: 'at Child.Run()', type: 'ChildError' }],
            raw_stack_trace: 'at Root.Run()',
            type: 'Root'
        };

        // Act
        const text = getErrorInfoStackTrace(error);

        // Assert
        expect(text).toContain('at Root.Run()');
        expect(text).toContain('ChildError: child failed');
        expect(text).toContain('at Child.Run()');
    });

    it('copies a raw trace once, without a second header or the children it already prints', () => {
        // Arrange
        const raw = 'ExceptionGroup: two failed\n  +---- 1 ----\n  | ValueError: bad value\n  +---- 2 ----\n  | KeyError: missing';
        const error = {
            inner_errors: [
                { message: 'bad value', stack_trace: [{ name: 'parse' }], type: 'ValueError' },
                { message: 'missing', stack_trace: [{ name: 'lookup' }], type: 'KeyError' }
            ],
            message: 'two failed',
            raw_stack_trace: raw,
            type: 'ExceptionGroup'
        };

        // Act
        const text = getErrorInfoStackTrace(error);

        // Assert
        expect(text).toBe(`${raw}\r\n`);
    });

    it('copies a cause the raw trace does not print', () => {
        // Arrange
        const error = {
            inner: { message: 'Timeout expired', stack_trace: [{ declaring_type: 'SqlCommand', name: 'Execute' }], type: 'SqlException' },
            message: 'Save failed',
            raw_stack_trace: 'at Orders.Save() in Orders.cs:line 10',
            type: 'SaveException'
        };

        // Act
        const text = getErrorInfoStackTrace(error);

        // Assert
        expect(text).toContain('SqlException: Timeout expired');
        expect(text).toContain('at SqlCommand.Execute()');
        expect(text).toContain('at Orders.Save()');
    });
});
