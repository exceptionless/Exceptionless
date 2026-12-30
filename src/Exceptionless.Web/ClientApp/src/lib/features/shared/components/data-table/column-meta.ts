export interface DataTableColumnMeta {
    class?: string;
    enableDateFormat?: boolean;
    enableWrapping?: boolean;
}

export function getDataTableColumnMeta(meta: unknown): DataTableColumnMeta {
    return (meta ?? {}) as DataTableColumnMeta;
}

export function supportsColumnDateFormat(meta: unknown): boolean {
    return getDataTableColumnMeta(meta).enableDateFormat === true;
}

export function supportsColumnWrapping(meta: unknown): boolean {
    return getDataTableColumnMeta(meta).enableWrapping === true;
}
