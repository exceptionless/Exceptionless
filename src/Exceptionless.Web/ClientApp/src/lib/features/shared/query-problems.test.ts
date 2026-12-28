import { ProblemDetails } from '@foundatiofx/fetchclient';
import { error } from '@sveltejs/kit';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { canKeepLoadedData, showInvalidQueryProblem } from './query-problems';

const mocks = vi.hoisted(() => ({ toastError: vi.fn() }));

vi.mock('svelte-sonner', () => ({ toast: { error: mocks.toastError } }));

function createNotFoundError(): unknown {
    try {
        error(404, 'Not found');
    } catch (notFound) {
        return notFound;
    }
}

function createProblem(status: number, title?: string): ProblemDetails {
    const problem = new ProblemDetails();
    problem.status = status;
    problem.title = title;
    return problem;
}

describe('canKeepLoadedData', () => {
    it.each([
        { error: createProblem(503), expected: true, isRefetchError: true, name: 'a refresh that fails with a server error' },
        { error: new TypeError('Failed to fetch'), expected: true, isRefetchError: true, name: 'a refresh that never reaches the server' },
        { error: createNotFoundError(), expected: false, isRefetchError: true, name: 'a refresh that returns 404' },
        { error: createProblem(403), expected: false, isRefetchError: true, name: 'a refresh that is denied' },
        { error: createProblem(426), expected: false, isRefetchError: true, name: 'a refresh that needs an upgrade' },
        { error: createProblem(503), expected: false, isRefetchError: false, name: 'a failed first load' },
        { error: null, expected: false, isRefetchError: false, name: 'a successful query' }
    ])('returns $expected for $name', ({ error, expected, isRefetchError }) => {
        // Arrange
        const query = { error, isRefetchError };

        // Act
        const canKeep = canKeepLoadedData(query);

        // Assert
        expect(canKeep).toBe(expected);
    });
});

describe('showInvalidQueryProblem', () => {
    beforeEach(() => {
        mocks.toastError.mockReset();
    });

    it('shows the API message for a rejected filter', () => {
        // Arrange
        const problem = createProblem(400, 'Leading wildcards such as *timeout* are not supported.');

        // Act
        const shown = showInvalidQueryProblem(problem);

        // Assert
        expect(shown).toBe(true);
        expect(mocks.toastError).toHaveBeenCalledWith('Leading wildcards such as *timeout* are not supported.');
    });

    it.each([
        [426, 'Upgrade'],
        [503, 'Unavailable']
    ])('ignores a %i problem', (status, title) => {
        // Arrange
        const problem = createProblem(status, title);

        // Act
        const shown = showInvalidQueryProblem(problem);

        // Assert
        expect(shown).toBe(false);
        expect(mocks.toastError).not.toHaveBeenCalled();
    });

    it('ignores errors that are not problem details', () => {
        // Arrange
        const error = new Error('network');

        // Act
        const shown = showInvalidQueryProblem(error);

        // Assert
        expect(shown).toBe(false);
        expect(mocks.toastError).not.toHaveBeenCalled();
    });
});
