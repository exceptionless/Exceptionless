export type {
    ClientConfiguration,
    DiscardedEnvironment,
    NewProject,
    NewProjectEnvironment,
    NotificationSettings,
    ProjectDiscardedEnvironments,
    ProjectEnvironment,
    ProjectEnvironmentSettings,
    UpdateProject,
    UpdateProjectEnvironment,
    UpdateProjectEnvironmentSettings,
    ViewProject
} from '#generated/api.ts';

export interface ClientConfigurationSetting {
    key: string;
    value: string;
}

export interface ProjectStacking {
    latest_version: number;
    previous_version?: number;
    /** The rules text, one rule per line. */
    rules?: string;
    transition_ends_utc?: string;
    version: number;
    versions: StackingVersion[];
}

export interface SourceMapArtifact {
    created_utc: string;
    file_name?: string;
    generated_file_url: string;
    id: string;
    is_auto_downloaded: boolean;
    last_used_utc?: string;
    size: number;
    source_map_url?: string;
}

export interface StackingPreview {
    events_sampled: number;
    merged_stacks: number;
    merges: StackingPreviewStack[][];
    split_stacks: number;
    splits: StackingPreviewSplit[];
    stacks_after: number;
    stacks_before: number;
    version: number;
}

export interface StackingPreviewSplit {
    new_stack_count: number;
    stack: StackingPreviewStack;
}

export interface StackingPreviewStack {
    id: string;
    title: string;
}

export interface StackingVersion {
    description: string;
    name: string;
    version: number;
}
