import { ProblemDetails } from '@foundatiofx/fetchclient';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { showInvalidQueryProblem } from './query-problems';

const mocks = vi.hoisted(() => ({ toastError: vi.fn() }));

vi.mock('svelte-sonner', () => ({ toast: { error: mocks.toastError } }));

function createProblem(status: number, title?: string): ProblemDetails {
    const problem = new ProblemDetails();
    problem.status = status;
    problem.title = title;
    return problem;
}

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

    it.each([createProblem(426, 'Upgrade'), createProblem(503, 'Unavailable'), new Error('network')])('ignores other failures', (error) => {
        // Arrange & Act
        const shown = showInvalidQueryProblem(error);

        // Assert
        expect(shown).toBe(false);
        expect(mocks.toastError).not.toHaveBeenCalled();
    });
});
