# Svelte ClientApp

This directory is the only Exceptionless application frontend. Svelte 5 serves the app at `/`. All frontend/UI/page/component/form/route work belongs here.

Use root routes and `$app/paths` resolution for maintained navigation. `#!/` and `#/` are supported only as incoming compatibility links. Keep their coverage in `legacy-links` tests, and preserve `satellizer_token` so existing sessions survive the cutover.

Stack action links from emails and Slack require authentication and explicit confirmation. Opening, reloading, or cancelling an action link must never mutate the stack. Keep confirmation and failed-update recovery covered alongside incoming-link compatibility.

## Tooling

Run commands from this directory.

| Task                | Command                   |
| ------------------- | ------------------------- |
| Install deps        | `npm ci`                  |
| Dev server          | `npm run dev`             |
| Build               | `npm run build`           |
| Unit tests          | `npm run test:unit`       |
| E2E tests           | `npm run test:e2e`        |
| Storybook           | `npm run storybook`       |
| Generate API models | `npm run generate-models` |

Use focused verification while iterating. Do not run broad Svelte validation after every small edit. Run `npm run validate` only for pre-push/pre-PR verification when there are pending unpushed frontend changes in this app, or when the user explicitly asks for it. It runs formatters with write access. Check the diff before and after, and stage only changes that belong to the task. Don’t revert unrelated user edits.

## App Rules

- Use explicit `// Arrange`, `// Act`, and `// Assert` sections in JavaScript/TypeScript tests and Storybook play functions. Each test has exactly one of each section. Separate sections with blank lines and keep assertions out of the action.
- Before adding tests, check existing coverage and name the distinct regression being protected. Extend or parameterize an existing scenario where possible; do not duplicate coverage or test framework/implementation details just to add tests.
- Prefer Vitest for logic, data matrices, and component state; reserve Playwright for real browser integration, layout, and user journeys. Share expensive setup within a coherent journey using `test.step`, while retaining useful failure diagnostics. Keep representative browser coverage when moving repeated cases to Vitest.
- Browser shards use isolated application instances and one worker each because some tests change the shared administrator's preferences. New tests must own and clean up their data and must not depend on file order. Use condition-based waits and bounded request assertions; retain intentional observation windows only when testing the absence of repeated work.
- Use Svelte 5 patterns: runes, snippets, Svelte event attributes such as `onclick`, and typed TypeScript.
- Organize code by feature under `src/lib/features`; match the nearest existing feature before adding files.
- Use generated API types and feature-local `api.svelte.ts`, `models.ts`, `schemas.ts`, and `validators.ts` patterns.
- Use TanStack Query for server state and TanStack Form with Zod for forms.
- Use `createQueryParameters` from `#shared/query-params/index.ts` for route query parameters instead of ad-hoc URL parsing.
- Prefer shared components and formatters from `#comp`, `#shared`, and `#lib` before creating new primitives. These are `package.json` subpath imports, so specifiers name the file on disk, such as `#lib/utils.ts`, `#comp/ui/button/index.ts`, or `#comp/logo.svelte`.
- Use the shared data table with its paging and pagination controls from `#comp/data-table/index.ts` for lists. Do not build your own pager.
- Do not send a value that is the same as the API default, such as a page limit. Do formatting and unit conversion with the shared formatters, and ask the API for a value they can use instead of parsing it in the client.
- Use the typography components from `#comp/typography/index.ts`, such as `Muted`, `P`, `H3`, and `A`, instead of raw text elements with text classes.
- Use installed shadcn-svelte components from `#comp/ui/*`; check `components.json` and the `src/lib/features/shared/components/ui` directory before importing a component.

## Applying Installed Skills

- Repository conventions govern application changes when an upstream skill uses generic examples. Keep the existing operational UI, theme, and typography; an ordinary component change does not require a redesign.
- Do not run the shadcn-svelte "Design Systems from DESIGN.md" workflow on this app. It rewrites the theme from `DESIGN.md`, but here `src/app.css` is the source and the root `DESIGN.md` describes it.
- Run component CLI commands from this directory with `npx shadcn-svelte@latest`. Resolve imports through `components.json`; this app uses `#comp/ui/*`. The CLI writes `.js` specifiers, so rename them to the `.ts` files they import after adding a component. Use `@lucide/svelte` unless the app's configured icon library changes.
- Import only installed components. Use existing `RadioGroup` or `Select` for options and `Card`, `Alert`, or other installed primitives for empty states; add `ToggleGroup`, `Empty`, or other registry components only when the requested design needs them.

## Local URLs

- Svelte app: `https://web-ex.dev.localhost:7131/`
- API health: `https://api-ex.dev.localhost:7111/api/v2/about`
- API health fallback for command-line tools with local TLS issues: `http://api-ex.dev.localhost:7110/api/v2/about`

Browser automation, E2E tests, and smoke tests must target local URLs unless the user explicitly provides an external URL and asks to use it.
