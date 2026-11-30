import { PUBLIC_BASE_URL } from '#features/shared/environment.ts';

export function getApiUrl(path = ''): string {
    return getServerUrl(`api/v2${path ? `/${path.replace(/^\/+/, '')}` : ''}`);
}

/** EX_ApiUrl may point to a separate API origin; an unset value uses the UI origin. */
export function getServerUrl(path: string): string {
    const base = (PUBLIC_BASE_URL ?? '').trim().replace(/\/+$/, '');
    return `${base}/${path.replace(/^\/+/, '')}`;
}

/**
 * Some hosts and proxies reject a URL path segment longer than 260 characters (IIS/HTTP.sys, for example, answer 400 Bad Request).
 * Ten 24-character ids joined with commas stay under that, so multi-id routes send their ids in batches of this size.
 */
export const MAX_IDS_PER_PATH_SEGMENT = 10;

/** Splits ids into comma-joined batches that each fit in one URL path segment. */
export function toIdPathSegments(ids: readonly string[] | undefined, size = MAX_IDS_PER_PATH_SEGMENT): string[] {
    if (!ids?.length) {
        return [];
    }

    const segments: string[] = [];
    for (let index = 0; index < ids.length; index += size) {
        segments.push(ids.slice(index, index + size).join(','));
    }

    return segments;
}
