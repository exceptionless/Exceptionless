export interface AssistantContext {
    kind: 'event' | 'project' | 'stack';
    title?: string;
}

export interface AssistantStarter {
    label: string;
    prompt: string;
}

/** Asks for the duplicates that the suggestions in the app, which come from fixed rules, can't find. */
export const findDuplicatesPrompt =
    'Which open stacks are really the same problem? Look further than the suggested duplicates: compare their errors, and show me the evidence before you merge anything.';

const isDuplicateStarter: AssistantStarter = {
    label: 'Is it a duplicate?',
    prompt: 'Is this stack the same problem as another one? Look further than the suggested duplicates, and show me the evidence before you merge anything.'
};

/** Starter prompts that fit what the user is looking at. */
export function getAssistantStarters(context: AssistantContext | undefined): AssistantStarter[] {
    switch (context?.kind) {
        case 'event':
            return [
                { label: 'Explain this error', prompt: 'Explain this event and what most likely caused it.' },
                { label: 'How do I fix it?', prompt: 'How do I fix the error in this event? Include a code example if it helps.' },
                { label: 'Is it getting worse?', prompt: 'How often does this stack occur, and is it getting worse?' },
                isDuplicateStarter
            ];
        case 'project':
            return [
                { label: 'Top errors in this project', prompt: 'What are the top errors in this project over the last 24 hours?' },
                { label: 'What’s new?', prompt: 'Which new stacks appeared in this project in the last 24 hours?' },
                { label: 'Set up a client', prompt: 'How do I configure a client to send events to this project?' },
                { label: 'Find duplicate stacks', prompt: findDuplicatesPrompt }
            ];
        case 'stack':
            return [
                { label: 'Summarize this stack', prompt: 'Summarize this stack: what fails, how often, and who is affected.' },
                { label: 'Why is this happening?', prompt: 'Why is this stack happening? Look at its recent events for clues.' },
                { label: 'How do I fix it?', prompt: 'How do I fix this stack? Include a code example if it helps.' },
                isDuplicateStarter
            ];
        default:
            return [
                { label: 'Top errors in the last 24 hours', prompt: 'What are my top errors in the last 24 hours?' },
                { label: 'What’s new?', prompt: 'Which new stacks appeared in the last 24 hours?' },
                { label: 'What needs attention?', prompt: 'Which open stacks occurred most recently and need attention?' },
                { label: 'Find duplicate stacks', prompt: findDuplicatesPrompt }
            ];
    }
}
