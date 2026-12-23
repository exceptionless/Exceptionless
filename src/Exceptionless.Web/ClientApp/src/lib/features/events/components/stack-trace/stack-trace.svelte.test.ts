import { cleanup, render } from '@testing-library/svelte';
import { afterEach, describe, expect, it } from 'vitest';

import type { ErrorInfo, SimpleErrorInfo } from '#features/events/models/event-data.ts';

import SimpleStackTrace from '../simple-stack-trace/simple-stack-trace.svelte';
import StackTrace from './stack-trace.svelte';

afterEach(cleanup);

function expectHorizontalStackTraceScroll(container: HTMLElement) {
    const stackTrace = container.querySelector('pre');

    expect(stackTrace).not.toBeNull();
    expect(stackTrace?.classList).toContain('max-w-full');
    expect(stackTrace?.classList).toContain('overflow-x-auto');
    expect(stackTrace?.classList).toContain('whitespace-pre');
    expect(stackTrace?.classList).not.toContain('whitespace-pre-wrap');
    expect(stackTrace?.classList).not.toContain('wrap-break-word');
}

describe('StackTrace', () => {
    it('keeps structured stack frames on separate unwrapped rows with horizontal scrolling', () => {
        const error: ErrorInfo = {
            message: 'The CancellationTokenSource has been disposed.',
            stack_trace: [
                {
                    data: { ILOffset: 363 },
                    declaring_namespace: 'System.Threading.Tasks.Dataflow',
                    declaring_type: 'TransformManyBlock`2',
                    name: 'Initialize',
                    parameters: [
                        {
                            name: 'processMessageAction',
                            type: 'Action`1',
                            type_namespace: 'System'
                        },
                        {
                            name: 'dataflowBlockOptions',
                            type: 'ExecutionDataflowBlockOptions',
                            type_namespace: 'System.Threading.Tasks.Dataflow'
                        }
                    ]
                },
                {
                    declaring_namespace: 'System.Threading',
                    declaring_type: 'CancellationTokenSource',
                    name: 'ThrowObjectDisposedException'
                }
            ],
            type: 'ObjectDisposedException'
        };

        const { container } = render(StackTrace, { error });
        const frames = container.querySelector<HTMLElement>('[data-slot="stack-trace-frames"]');
        const frameContents = container.querySelectorAll<HTMLElement>('[data-slot="stack-trace-frame-content"]');
        const frameRows = container.querySelectorAll<HTMLElement>('[data-slot="stack-trace-frame"]');

        expectHorizontalStackTraceScroll(container);
        expect(frames?.classList).toContain('flex-col');
        expect(frameRows).toHaveLength(2);
        expect(frameContents).toHaveLength(2);
        expect([...frameRows].every((frame) => !frame.classList.contains('flex-wrap'))).toBe(true);
        expect([...frameContents].every((frame) => frame.classList.contains('whitespace-nowrap'))).toBe(true);
        expect(frameContents[0]?.textContent).toContain('at System.Threading.Tasks.Dataflow.TransformManyBlock`2.Initialize');
        expect(frameContents[1]?.textContent).toContain('at System.Threading.CancellationTokenSource.ThrowObjectDisposedException');
    });

    it('keeps simple stack frames on one line with horizontal scrolling', () => {
        const error: SimpleErrorInfo = {
            message: 'Simple stack trace',
            stack_trace: 'at Example.Run(String value) in /src/Example.cs:line 42',
            type: 'System.Exception'
        };

        const { container } = render(SimpleStackTrace, { error });

        expectHorizontalStackTraceScroll(container);
    });

    it('shows the raw stack trace for a level that has no parsed frames', () => {
        // Arrange
        const error: ErrorInfo = {
            message: 'boom',
            raw_stack_trace: 'at Example.Run() in Example.cs:line 3',
            type: 'System.Exception'
        };

        // Act
        const { container } = render(StackTrace, { error });

        // Assert
        expect(container.querySelector('[data-slot="raw-stack-trace"]')?.textContent).toBe('at Example.Run() in Example.cs:line 3');
        expect(container.querySelector('[data-slot="stack-trace-frames"]')).toBeNull();
    });

    it('shows the raw stack trace the runtime printed over the frames the server parsed from it', () => {
        // Arrange
        const error: ErrorInfo = {
            raw_stack_trace: 'TypeError: x is undefined\n    at submitOrder (checkout.ts:42:13)',
            stack_trace: [{ column: 13, file_name: 'checkout.ts', line_number: 42, name: 'submitOrder' }],
            type: 'TypeError'
        };

        // Act
        const { container } = render(StackTrace, { error });

        // Assert
        expect(container.querySelector('[data-slot="raw-stack-trace"]')?.textContent).toContain('at submitOrder (checkout.ts:42:13)');
        expect(container.querySelector('[data-slot="stack-trace-frames"]')).toBeNull();
    });

    it('does not repeat the header a raw stack trace already starts with', () => {
        // Arrange
        const error: ErrorInfo = {
            message: 'Connection refused',
            raw_stack_trace: 'java.net.ConnectException: Connection refused\n\tat sun.nio.ch.Net.connect(Net.java:579)',
            type: 'java.net.ConnectException'
        };

        // Act
        const { container } = render(StackTrace, { error });

        // Assert
        expect(container.querySelector('pre')?.textContent?.match(/java\.net\.ConnectException/g)).toHaveLength(1);
        expect(container.querySelector('[data-slot="raw-stack-trace"]')?.textContent).toBe(error.raw_stack_trace);
    });

    it('shows source-mapped frames instead of the minified raw stack trace', () => {
        // Arrange
        const error: ErrorInfo = {
            raw_stack_trace: '    at a (app.min.js:1:4022)',
            stack_trace: [{ data: { '@source_map': true }, file_name: 'src/checkout.ts', line_number: 42, name: 'submitOrder' }],
            type: 'TypeError'
        };

        // Act
        const { container } = render(StackTrace, { error });

        // Assert
        expect(container.querySelectorAll('[data-slot="stack-trace-frame"]')).toHaveLength(1);
        expect(container.querySelector('[data-slot="raw-stack-trace"]')).toBeNull();
    });

    it('does not repeat causes the server parsed out of a raw stack trace', () => {
        // Arrange
        const error: ErrorInfo = {
            inner: { message: 'Deadlock found', stack_trace: [{ declaring_type: 'Driver', name: 'Execute' }], type: 'java.sql.SQLException' },
            message: 'Save failed',
            raw_stack_trace:
                'com.acme.SaveException: Save failed\n\tat com.acme.Orders.save(Orders.java:10)\nCaused by: java.sql.SQLException: Deadlock found\n\tat Driver.Execute(Driver.java:5)',
            stack_trace: [{ declaring_type: 'Orders', name: 'save' }],
            type: 'com.acme.SaveException'
        };

        // Act
        const { container } = render(StackTrace, { error });

        // Assert
        expect(container.querySelectorAll('[data-slot="raw-stack-trace"]')).toHaveLength(1);
        expect(container.querySelector('[data-slot="stack-trace-frames"]')).toBeNull();
        expect(container.textContent).toContain('Caused by: java.sql.SQLException: Deadlock found');
    });

    it('shows a cause the raw stack trace does not print', () => {
        // Arrange
        const error: ErrorInfo = {
            inner: { message: 'Timeout expired', stack_trace: [{ declaring_type: 'SqlCommand', name: 'Execute' }], type: 'SqlException' },
            message: 'Save failed',
            raw_stack_trace: 'at Orders.Save() in Orders.cs:line 10',
            type: 'SaveException'
        };

        // Act
        const { container } = render(StackTrace, { error });

        // Assert
        expect(container.textContent).toContain('Timeout expired');
        expect(container.textContent).toContain('at SqlCommand.Execute');
        expect(container.querySelector('[data-slot="raw-stack-trace"]')?.textContent).toBe(error.raw_stack_trace);
    });

    it('shows only the aggregate children the raw stack trace does not print', () => {
        // Arrange
        const error: ErrorInfo = {
            inner_errors: [
                { message: 'bad value', stack_trace: [{ name: 'parse' }], type: 'ValueError' },
                { message: 'added later', stack_trace: [{ name: 'lookup' }], type: 'KeyError' }
            ],
            message: 'two failed',
            raw_stack_trace: 'ExceptionGroup: two failed\n  +---- 1 ----\n  | ValueError: bad value',
            type: 'ExceptionGroup'
        };

        // Act
        const { container } = render(StackTrace, { error });

        // Assert
        const children = container.querySelectorAll('[data-slot="aggregate-child"]');
        expect(children).toHaveLength(1);
        expect(children[0]?.textContent).toContain('added later');
    });

    it('renders each aggregate child with its own header and frames', () => {
        // Arrange
        const error: ErrorInfo = {
            inner_errors: [
                { message: 'first failed', stack_trace: [{ declaring_type: 'A', name: 'One' }], type: 'System.IOException' },
                { message: 'second failed', raw_stack_trace: 'at B.Two()', type: 'System.TimeoutException' }
            ],
            message: 'One or more errors occurred.',
            type: 'System.AggregateException'
        };

        // Act
        const { container } = render(StackTrace, { error });

        // Assert
        const children = container.querySelectorAll('[data-slot="aggregate-child"]');
        expect(children).toHaveLength(2);
        expect(children[0]?.textContent).toContain('System.IOException:first failed');
        expect(children[0]?.textContent).toContain('at A.One');
        expect(children[1]?.textContent).toContain('System.TimeoutException:second failed');
        expect(children[1]?.textContent).toContain('at B.Two()');
    });
});
