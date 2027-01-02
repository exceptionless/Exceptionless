// TODO: Remove this reference.
import type { ViewProject } from '#features/projects/models.ts';

import { isJSONString, isObject } from '#shared/typing.ts';
import { buildUrl } from '#shared/url.ts';

import type { PersistentEvent } from './models';
import type { ErrorInfo, InnerErrorInfo, ParameterInfo, SimpleErrorInfo, StackFrameInfo } from './models/event-data';

export interface DisplayedError {
    error: ErrorInfo;
    /** The aggregate children to show under the error, without those its raw trace already prints. */
    innerErrors: InnerErrorInfo[];
    /** The raw traces shown so far, which may print the error's children too. */
    printed: string;
}

export type ErrorData = {
    data: Record<string, unknown>;
    message: string;
    type: string;
};

export type ExtendedDataItem = {
    data: unknown;
    promoted?: boolean;
    title: string;
};

/** Returns the error, its inner chain, and every aggregate child (depth first). */
export function getAllErrors<T extends ErrorInfo | InnerErrorInfo>(error: T | undefined): T[] {
    const errors: T[] = [];
    for (const current of getErrors(error)) {
        errors.push(current);
        for (const child of current.inner_errors ?? []) {
            errors.push(...getAllErrors(child as T));
        }
    }

    return errors;
}

/**
 * The error and its inner chain whose stack traces are shown, outermost first. A raw trace often prints the causes and
 * children the server parsed out of it (Exception.ToString(), Java's "Caused by:", a Python traceback), so those aren't
 * repeated. Pass the raw traces already shown around the error as `printed`.
 */
export function getDisplayedErrors(error: ErrorInfo | undefined, printed = ''): DisplayedError[] {
    const errors: DisplayedError[] = [];
    for (const current of getErrors(error)) {
        if (isPrintedIn(printed, current)) {
            continue;
        }

        if (showsRawStackTrace(current)) {
            printed += `${current.raw_stack_trace}\n`;
        }

        const innerErrors = (current.inner_errors ?? []).filter((child) => !isTreePrintedIn(printed, child));
        errors.push({ error: current, innerErrors, printed });
    }

    return errors;
}

export function getErrorData(event: PersistentEvent): ErrorData[] {
    const exceptions = getErrorsFromEvent(event);
    return exceptions
        .map((ex: ErrorInfo | SimpleErrorInfo) => {
            const getAdditionalData = (error: ErrorInfo | SimpleErrorInfo) => {
                if (!error.data) {
                    return;
                }

                const extendedData = error.data['@ext'];
                let additionalData: Record<string, unknown> = {};

                if (isObject(extendedData)) {
                    additionalData = { ...extendedData };
                } else if (isJSONString(extendedData)) {
                    const parsedExtendedData: unknown = JSON.parse(extendedData);
                    if (isObject(parsedExtendedData)) {
                        additionalData = { ...parsedExtendedData };
                    } else {
                        additionalData['@ext'] = parsedExtendedData;
                    }
                } else if (extendedData !== undefined && extendedData !== null) {
                    additionalData['@ext'] = extendedData;
                }

                Object.entries(error.data).forEach(([key, value]) => {
                    if (!key.startsWith('@')) {
                        additionalData[key] = value;
                    }
                });

                return Object.keys(additionalData).length > 0 ? additionalData : undefined;
            };

            const data = getAdditionalData(ex);
            if (!data) {
                return;
            }

            const errorType = ex.type || 'Unknown';
            return <ErrorData>{
                data: data,
                message: ex.message,
                type: errorType
            };
        })
        .filter((errorData) => !!errorData) as ErrorData[];
}

export function getErrorInfoStackTrace(error: ErrorInfo, printed = ''): string {
    function buildStackFrames(errors: ErrorInfo[]) {
        let frames = '';
        errors.forEach((error, index) => {
            const stackTrace = error.stack_trace;
            if (showsRawStackTrace(error)) {
                frames += `${error.raw_stack_trace}\r\n`;

                if (index < errors.length - 1) {
                    frames += '--- End of inner exception stack trace ---';
                }
            } else if (stackTrace?.length) {
                stackTrace.forEach((trace) => {
                    frames += `${getStackFrame(trace)}\r\n`;
                });

                if (index < errors.length - 1) {
                    frames += '--- End of inner exception stack trace ---';
                }
            }
        });

        return frames;
    }

    const displayed = getDisplayedErrors(error, printed);
    const errors = displayed.map((current) => current.error);
    // Any error in the chain can carry inner_errors, not just the outermost one.
    const aggregate = displayed
        .flatMap((current) => current.innerErrors.map((child) => getErrorInfoStackTrace(child as ErrorInfo, current.printed)))
        .map((child) => `\r\n--- Inner error ---\r\n${child}`)
        .join('');
    return getStackTraceHeader(errors.filter((current) => !rawStackTraceHasHeader(current))) + buildStackFrames(errors.reverse()) + aggregate;
}

export function getErrors<T extends ErrorInfo | SimpleErrorInfo>(error: T | undefined): T[] {
    const errors: T[] = [];
    let current: T | undefined = error;
    while (current) {
        errors.push(current);
        current = current?.inner as T | undefined;
    }

    return errors;
}

export function getErrorType(event: PersistentEvent) {
    const error = event.data?.['@error'];
    if (error) {
        const type = getTargetInfoExceptionType(error);
        return type || error.type || 'Unknown';
    }

    const simpleError = event.data?.['@simple_error'];
    return simpleError?.type || 'Unknown';
}

export function getExtendedDataItems(event: PersistentEvent, project?: ViewProject): ExtendedDataItem[] {
    const items: ExtendedDataItem[] = [];
    const promotedTabIndexes = new Map((project?.promoted_tabs ?? []).map((tab, index) => [tab, index]));

    for (const [key, data] of Object.entries(event.data ?? {})) {
        const knownDataKeys = ['haserror', 'sessionend'];
        if (key.startsWith('@') || knownDataKeys.includes(key)) {
            continue;
        }

        const promoted = project?.promoted_tabs?.includes(key) ?? false;
        items.push({ data, promoted, title: key });
    }

    return items.sort((a, b) => {
        if (a.promoted && b.promoted) {
            return (promotedTabIndexes.get(a.title) ?? Number.MAX_SAFE_INTEGER) - (promotedTabIndexes.get(b.title) ?? Number.MAX_SAFE_INTEGER);
        }

        if (a.promoted !== b.promoted) {
            return a.promoted ? -1 : 1;
        }

        return a.title.localeCompare(b.title);
    });
}

export function getLocation(event: PersistentEvent) {
    const location = event.data?.['@location'];
    if (!location) {
        return null;
    }

    return [location.locality, location.level1, location.country]
        .filter((value) => value?.length)
        .reduce((a, b, index) => {
            a += (index > 0 ? ', ' : '') + b;
            return a;
        }, '');
}

export function getMessage(event: PersistentEvent) {
    const error = event.data?.['@error'];
    if (error) {
        return getTargetInfoMessage(error) || event.message;
    }

    return event.message;
}

export function getRequestInfoPath(event: PersistentEvent) {
    const requestInfo = event.data?.['@request'];
    return requestInfo ? requestInfo.path : null;
}

export function getRequestInfoUrl(event: PersistentEvent) {
    const requestInfo = event.data?.['@request'];
    if (requestInfo) {
        return buildUrl(requestInfo.is_secure, requestInfo.host, requestInfo.port, requestInfo.path, requestInfo.query_string);
    }

    return null;
}

export function getSimpleErrorInfoStackTrace(error: SimpleErrorInfo) {
    function buildStackFrames(errors: SimpleErrorInfo[]) {
        let frames = '';
        errors.forEach((error, index) => {
            const stackTrace = error.stack_trace;
            if (stackTrace) {
                frames += stackTrace.replace(' ', '');

                if (index < errors.length - 1) {
                    frames += '--- End of inner error stack trace ---';
                }
            }
        });

        return frames;
    }

    const errors = getErrors(error);
    return getStackTraceHeader(errors) + buildStackFrames(errors.reverse());
}

export function getStackFrame(frame: StackFrameInfo) {
    if (!frame) {
        return '<null>\r\n';
    }

    const typeNameParts = [];
    if (frame.declaring_namespace) {
        typeNameParts.push(frame.declaring_namespace);
    }

    if (frame.declaring_type) {
        typeNameParts.push(frame.declaring_type);
    }

    typeNameParts.push(frame.name || '<anonymous>');

    let result = `at ${typeNameParts.join('.').replace('+', '.')}`;

    if (frame.generic_arguments && frame.generic_arguments.length > 0) {
        result += `[${frame.generic_arguments.join(',')}]`;
    }

    result += getParameters(frame.parameters);
    if (frame.data && (frame.data.ILOffset || frame.data.NativeOffset)) {
        result += ` at offset ${frame.data.ILOffset || frame.data.NativeOffset}`;
    }

    if (frame.file_name) {
        result += ` in ${frame.file_name}`;
        if (frame.line_number) {
            result += `:line ${frame.line_number}`;
        }

        if (frame.column) {
            result += `:col ${frame.column}`;
        }
    }

    return result;
}

export function getStackTrace(event: PersistentEvent): string | undefined {
    const error = event.data?.['@error'];
    if (error) {
        return getErrorInfoStackTrace(error);
    }

    const simpleError = event.data?.['@simple_error'];
    return simpleError?.stack_trace;
}

export function getTargetInfo(error: ErrorInfo) {
    return error.data?.['@target'];
}

export function getTargetInfoExceptionType(error: ErrorInfo) {
    const target = getTargetInfo(error);
    return target?.ErrorType;
}

export function getTargetInfoMessage(error: ErrorInfo) {
    const target = getTargetInfo(error);
    return target?.Message;
}

export function getTargetInfoMethod(error: ErrorInfo) {
    const target = getTargetInfo(error);
    return target?.Method;
}

export function hasErrorOrSimpleError(event: null | PersistentEvent): boolean {
    return !!event?.data?.['@error'] || !!event?.data?.['@simple_error'];
}

/**
 * Java, Python, Ruby and PHP print the error's type and message above its frames, so a raw trace that starts with the
 * type already has the header.
 */
export function rawStackTraceHasHeader(error: InnerErrorInfo): boolean {
    return !!error.type && showsRawStackTrace(error) && error.raw_stack_trace!.trimStart().startsWith(error.type);
}

/**
 * Shows the trace as the runtime printed it, which is what developers recognize on every platform. Frames are drawn only
 * for clients that send them structured, or once source maps have mapped them to the original code.
 */
export function showsRawStackTrace(error: InnerErrorInfo): boolean {
    return !!error.raw_stack_trace && !error.stack_trace?.some((frame) => frame.data?.['@source_map']);
}

function getErrorsFromEvent(event: PersistentEvent): ErrorInfo[] | SimpleErrorInfo[] {
    const error = event.data?.['@error'];
    if (error) {
        return getAllErrors(error);
    }

    const simpleError = event.data?.['@simple_error'];
    return getErrors(simpleError);
}

function getParameter(parameter: ParameterInfo) {
    let result = '';

    const parts = [];
    if (parameter.type_namespace) {
        parts.push(parameter.type_namespace);
    }

    if (parameter.type) {
        parts.push(parameter.type);
    }

    result += parts.join('.').replace('+', '.');

    if (parameter.generic_arguments && parameter.generic_arguments.length > 0) {
        result += `[${parameter.generic_arguments.join(',')}]`;
    }

    if (parameter.name) {
        result += ` ${parameter.name}`;
    }

    return result;
}

function getParameters(parameters?: ParameterInfo[]) {
    let result = '(';

    parameters?.forEach((parameter, index) => {
        if (index > 0) {
            result += ', ';
        }

        result += getParameter(parameter);
    });

    return result + ')';
}

function getStackTraceHeader<T extends ErrorInfo | SimpleErrorInfo>(errors: T[]) {
    let header = '';
    errors.forEach((error, index) => {
        if (index > 0) {
            header += ' ---> ';
        }

        const hasType = !!error.type;
        if (hasType) {
            header += `${error.type}: `;
        }

        if (error.message) {
            header += error.message;
        }

        if (hasType) {
            header += '\r\n';
        }
    });

    return header;
}

/** Whether the raw text already prints the error's type and message, and those of its aggregate children. */
function isPrintedIn(rawText: string, error: InnerErrorInfo): boolean {
    if (!rawText || error.raw_stack_trace) {
        return false;
    }

    const message = error.message?.trim().split('\n')[0]?.trim();
    return (
        (!error.type || rawText.includes(error.type)) &&
        (!message || rawText.includes(message)) &&
        (error.inner_errors ?? []).every((child) => isTreePrintedIn(rawText, child))
    );
}

function isTreePrintedIn(rawText: string, error: InnerErrorInfo): boolean {
    return getErrors(error as ErrorInfo).every((current) => isPrintedIn(rawText, current));
}
