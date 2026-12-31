// Decide which build jobs a pull request needs from the files it changes. Unknown files always need every job.
import { appendFileSync, readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const ALL_JOBS = ['api', 'client', 'docker', 'e2e'];

// The first matching rule wins.
const RULES = [
    // A backend test reads this client file, and a client test reads the published docs.
    [/^src\/Exceptionless\.Web\/ClientApp\/src\/lib\/features\/saved-views\/filter-definition-contract\.json$/, ALL_JOBS],
    [/^docs\/public\//, ['client']],
    [/^(docs|\.agents|\.claude|\.codex)\//, []],
    [/^(tests\/http\/)?[^/]+\.(md|http)$/, []],
    // Prettier checks the Markdown files of the client.
    [/^src\/Exceptionless\.Web\/ClientApp\/.*\.md$/, ['client']],
    [/^src\/Exceptionless\.Web\/ClientApp\//, ['client', 'docker', 'e2e']],
    [/^src\//, ['api', 'docker', 'e2e']],
    [/^tests\/Exceptionless\.Tests\//, ['api']]
];

export function selectJobs(files) {
    if (files.length === 0) {
        return ALL_JOBS;
    }

    const jobs = new Set(files.flatMap((file) => RULES.find(([pattern]) => pattern.test(file))?.[1] ?? ALL_JOBS));
    return ALL_JOBS.filter((job) => jobs.has(job));
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
    const files = readFileSync(0, 'utf8').split('\0').filter(Boolean);
    const jobs = selectJobs(files);
    const skipped = ALL_JOBS.filter((job) => !jobs.includes(job));
    const summary = `Changed files: ${files.length}. Jobs to run: ${jobs.join(', ') || 'none'}. Jobs to skip: ${skipped.join(', ') || 'none'}.`;
    console.log(summary);
    if (process.env.GITHUB_OUTPUT) {
        appendFileSync(process.env.GITHUB_OUTPUT, ALL_JOBS.map((job) => `${job}=${jobs.includes(job)}\n`).join(''));
    }

    if (process.env.GITHUB_STEP_SUMMARY) {
        appendFileSync(process.env.GITHUB_STEP_SUMMARY, `${summary}\n`);
    }
}
