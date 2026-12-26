import type { Plugin, ProxyOptions } from 'vite';

import adapter from '@sveltejs/adapter-static';
import { sveltekit } from '@sveltejs/kit/vite';
import tailwindcss from '@tailwindcss/vite';
import { svelteTesting } from '@testing-library/svelte/vite';
import MagicString from 'magic-string';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';
import { defineConfig } from 'vitest/config';

const apiTarget = process.env.API_HTTPS || process.env.API_HTTP;
const apiProxy: ProxyOptions = {
    changeOrigin: true,
    // Vite's HTTP/2 proxy keeps reading from the API after a browser disconnects, which would leave every push stream open.
    // Other methods must finish, because the app still sends events while a page closes.
    configure: (proxy) => {
        proxy.on('proxyReq', (request, { method }, response) => {
            if (method === 'GET') {
                response.once('close', () => request.destroy());
            }
        });
    },
    target: apiTarget
};

const port = Number(process.env.PORT) || 7131;
const codespaceName = process.env.CODESPACE_NAME;
const codespaceDomain = process.env.GITHUB_CODESPACES_PORT_FORWARDING_DOMAIN;
const hmr = codespaceName && codespaceDomain ? { clientPort: 443, host: `${codespaceName}-${port}.${codespaceDomain}`, protocol: 'wss' as const } : undefined;
const allowedHosts = ['web-ex.dev.localhost', 'localhost', '127.0.0.1'];
if (codespaceName && codespaceDomain) {
    allowedHosts.push(`${codespaceName}-${port}.${codespaceDomain}`);
}

const SVELTE_RUNTIME_DIAGNOSTICS_GLOBAL = '__exceptionlessSvelteEffectDepthDiagnostics';

// Svelte's useful effect-depth diagnostics are development-only. Preserve the
// minimal state-write tracking needed to diagnose production-only loops.
function svelteEffectDepthDiagnostics(): Plugin {
    const require = createRequire(import.meta.url);
    const packagePath = require.resolve('svelte/package.json');
    const packageDirectory = dirname(packagePath);
    const sourcesPath = join(packageDirectory, 'src/internal/client/reactivity/sources.js');
    const batchPath = join(packageDirectory, 'src/internal/client/reactivity/batch.js');

    const stateUpdateNeedle = '\tif (!same || (entry !== undefined && (entry.e || !source.equals.call(entry, value)))) {\n';
    const stateUpdateReplacement = `${stateUpdateNeedle}\t\tglobalThis.${SVELTE_RUNTIME_DIAGNOSTICS_GLOBAL}?.recordStateUpdate(source);\n`;
    const flushStartNeedle = '\tflush() {\n';
    const flushStartReplacement = `${flushStartNeedle}\t\tglobalThis.${SVELTE_RUNTIME_DIAGNOSTICS_GLOBAL}?.startFlush();\n\n`;
    const flushEndNeedle = '\t\t} finally {\n\t\t\tflush_count = 0;\n';
    const flushEndReplacement = `\t\t} finally {\n\t\t\tglobalThis.${SVELTE_RUNTIME_DIAGNOSTICS_GLOBAL}?.endFlush();\n\t\t\tflush_count = 0;\n`;
    const effectDepthNeedle = '\t} catch (error) {\n\t\tif (DEV) {\n\t\t\t// stack contains no useful information, replace it\n';
    const effectDepthReplacement = `\t} catch (error) {\n\t\tglobalThis.${SVELTE_RUNTIME_DIAGNOSTICS_GLOBAL}?.attachEffectDepthError(error, last_scheduled_effect);\n\n\t\tif (DEV) {\n\t\t\t// stack contains no useful information, replace it\n`;

    function findRuntimePatchTarget(code: string, id: string, needle: string) {
        const start = code.indexOf(needle);
        if (start < 0) {
            throw new Error(`Unable to instrument ${id}; the expected Svelte runtime source was not found.`);
        }

        if (code.indexOf(needle, start + needle.length) >= 0) {
            throw new Error(`Unable to instrument ${id}; the expected Svelte runtime source was found more than once.`);
        }

        return start;
    }

    function instrumentRuntime(code: string, id: string, replacements: [needle: string, replacement: string][]) {
        const instrumented = new MagicString(code, { filename: id });
        for (const [needle, replacement] of replacements) {
            const start = findRuntimePatchTarget(code, id, needle);
            instrumented.overwrite(start, start + needle.length, replacement);
        }

        return {
            code: instrumented.toString(),
            map: instrumented.generateMap({ hires: true, includeContent: true, source: id })
        };
    }

    function assertRuntimeShape() {
        const sources = readFileSync(sourcesPath, 'utf8');
        const batch = readFileSync(batchPath, 'utf8');
        findRuntimePatchTarget(sources, sourcesPath, stateUpdateNeedle);
        findRuntimePatchTarget(batch, batchPath, flushStartNeedle);
        findRuntimePatchTarget(batch, batchPath, flushEndNeedle);
        findRuntimePatchTarget(batch, batchPath, effectDepthNeedle);
    }

    return {
        apply: 'build',
        configResolved: assertRuntimeShape,
        enforce: 'pre',
        name: 'exceptionless-svelte-effect-depth-diagnostics',
        transform(code, id) {
            const path = id.split('?', 1)[0]?.replaceAll('\\', '/');
            if (path?.endsWith('/svelte/src/internal/client/reactivity/sources.js')) {
                return instrumentRuntime(code, id, [[stateUpdateNeedle, stateUpdateReplacement]]);
            }

            if (path?.endsWith('/svelte/src/internal/client/reactivity/batch.js')) {
                return instrumentRuntime(code, id, [
                    [flushStartNeedle, flushStartReplacement],
                    [flushEndNeedle, flushEndReplacement],
                    [effectDepthNeedle, effectDepthReplacement]
                ]);
            }
        }
    };
}

function svelteKitRuntimeDefines(): Plugin {
    let replacements = new Map<string, string>();

    return {
        apply: 'serve',
        configResolved(config) {
            replacements = new Map(
                Object.entries(config.define ?? {})
                    .filter(([key]) => key.startsWith('__SVELTEKIT_'))
                    .map(([key, value]) => [key, String(value)])
            );
        },
        enforce: 'pre',
        name: 'exceptionless-sveltekit-runtime-defines',
        transform(code, id) {
            if (!id.includes('/node_modules/@sveltejs/kit/src/runtime/') && !id.includes('\\node_modules\\@sveltejs\\kit\\src\\runtime\\')) {
                return;
            }

            let transformed = code;
            for (const [key, value] of replacements) {
                transformed = transformed.replaceAll(key, value);
            }

            return transformed === code ? undefined : { code: transformed, map: null };
        }
    };
}

export default defineConfig({
    build: {
        sourcemap: true,
        target: 'esnext'
    },
    clearScreen: false,
    logLevel: 'info',
    plugins: [
        tailwindcss(),
        sveltekit({
            adapter: adapter({
                fallback: 'index.html'
            }),
            compilerOptions: {
                experimental: {
                    async: false
                }
            },
            // Native CSP covers Vite responses and hashes the static SPA bootstrap at build time.
            // The published build must be served through ASP.NET: its header restricts these
            // runtime/Vite connection targets and supplies frame-ancestors, which meta cannot.
            // It also applies HTTPS upgrades from EnableSsl at runtime, preserving HTTP-only installs.
            csp: {
                directives: {
                    'base-uri': ['none'],
                    // Any HTTP(S) or WebSocket origin; ws: also permits wss:. These match what '*' would
                    // on an HTTP(S) page, which SvelteKit's CSP types do not accept.
                    'connect-src': ['http:', 'https:', 'ws:'],
                    'default-src': ['none'],
                    // Vite inlines small KaTeX fonts used by Exie's math renderer.
                    'font-src': ['self', 'data:', 'https://*.intercomcdn.com'],
                    'form-action': ['self'],
                    'frame-src': ['https://*.stripe.com', 'https://link.com', 'https://*.link.com', 'https://intercom-sheets.com'],
                    'img-src': [
                        'self',
                        'blob:',
                        'data:',
                        'https://*.link.com',
                        'https://js.intercomcdn.com',
                        'https://static.intercomassets.com',
                        'https://www.gravatar.com'
                    ],
                    'media-src': ['https://js.intercomcdn.com'],
                    'object-src': ['none'],
                    'script-src': ['self', 'strict-dynamic', 'https://*.stripe.com', 'https://*.intercom.io', 'https://js.intercomcdn.com'],
                    'style-src': ['self', 'unsafe-inline'],
                    // Explicitly deny workers; without this, worker-src falls back to script-src.
                    'worker-src': ['none']
                },
                mode: 'auto'
            }
        }),
        svelteKitRuntimeDefines(),
        svelteEffectDepthDiagnostics()
    ],
    server: {
        allowedHosts,
        hmr,
        port,
        proxy: {
            '/.well-known': apiProxy,
            '/api': { ...apiProxy, ws: true },
            '/docs': apiProxy,
            '/health': apiProxy,
            '/mcp': apiProxy,
            '/ready': apiProxy
        },
        strictPort: true,
        warmup: {
            clientFiles: ['src/routes/**/*.svelte']
        }
    },
    test: {
        projects: [
            {
                extends: './vite.config.ts',
                plugins: [svelteTesting()],

                test: {
                    clearMocks: true,
                    environment: 'jsdom',
                    exclude: ['src/lib/server/**'],
                    include: ['src/**/*.svelte.{test,spec}.{js,ts}'],
                    name: 'client',
                    setupFiles: ['./vitest-setup-client.ts']
                }
            },
            {
                extends: './vite.config.ts',

                test: {
                    environment: 'node',
                    exclude: ['src/**/*.svelte.{test,spec}.{js,ts}'],
                    include: ['src/**/*.{test,spec}.{js,ts}'],
                    name: 'server',
                    setupFiles: ['./vitest-setup-server.ts']
                }
            }
        ]
    }
});
