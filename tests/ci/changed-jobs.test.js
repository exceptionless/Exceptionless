import assert from 'node:assert/strict';
import { test } from 'node:test';

import { selectJobs } from './changed-jobs.js';

const ALL_JOBS = ['api', 'client', 'docker', 'e2e'];
const CLIENT = 'src/Exceptionless.Web/ClientApp';

for (const [name, files, expected] of [
    ['documentation needs no jobs', ['docs/docs/index.md', 'AGENTS.md', '.agents/skills/dogfood/SKILL.md', 'tests/http/events.http'], []],
    ['published documentation needs the client tests that read it', ['docs/public/setup.md.txt'], ['client']],
    ['backend tests need the API job', ['tests/Exceptionless.Tests/Jobs/EventPostJobTests.cs'], ['api']],
    ['backend code skips only the client job', ['src/Exceptionless.Core/Bootstrapper.cs'], ['api', 'docker', 'e2e']],
    ['client code skips only the API job', [`${CLIENT}/src/app.html`], ['client', 'docker', 'e2e']],
    ['client Markdown needs only the client job', [`${CLIENT}/AGENTS.md`], ['client']],
    ['a client file that backend tests read needs every job', [`${CLIENT}/src/lib/features/saved-views/filter-definition-contract.json`], ALL_JOBS],
    ['mixed files need the jobs of each file', ['README.md', 'tests/Exceptionless.Tests/A.cs', `${CLIENT}/README.md`], ['api', 'client']],
    ['an unknown file needs every job', ['docs/docs/index.md', 'global.json'], ALL_JOBS],
    ['build files need every job', ['.github/workflows/build.yaml'], ALL_JOBS],
    ['CI tooling needs every job', ['tests/ci/README.md'], ALL_JOBS],
    ['no known files need every job', [], ALL_JOBS]
]) {
    test(name, () => {
        // Arrange
        const changedFiles = files;

        // Act
        const jobs = selectJobs(changedFiles);

        // Assert
        assert.deepEqual(jobs, expected);
    });
}
