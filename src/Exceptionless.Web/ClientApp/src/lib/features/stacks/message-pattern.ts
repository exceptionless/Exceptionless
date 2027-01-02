import type { RelatedStack } from './models';

/** The fewest words that have to be the same in every message for a pattern to say something about them. */
const MINIMUM_SHARED_WORDS = 2;

/**
 * What the messages of log stacks have in common, with * where they differ: "User * signed in". Words with a digit count as
 * different, since ids and amounts vary. Undefined when the messages don't come from one template, or are all the same.
 */
export function getMessagePattern(stacks: Pick<RelatedStack, 'title' | 'type'>[]): string | undefined {
    if (stacks.some((stack) => stack.type !== 'log')) {
        return undefined;
    }

    const [first, ...others] = stacks.map((stack) => stack.title.trim().split(/\s+/));
    if (!first || others.length === 0 || others.some((words) => words.length !== first.length)) {
        return undefined;
    }

    const pattern = first.map((word, index) => (/[\d*]/.test(word) || others.some((words) => words[index] !== word) ? '*' : word));
    const differs = first.some((word, index) => others.some((words) => words[index] !== word));
    const sharedWords = pattern.filter((word) => /\p{L}/u.test(word));
    if (!differs || sharedWords.length < Math.max(MINIMUM_SHARED_WORDS, first.length / 2)) {
        return undefined;
    }

    return pattern.filter((word, index) => word !== '*' || pattern[index - 1] !== '*').join(' ');
}
