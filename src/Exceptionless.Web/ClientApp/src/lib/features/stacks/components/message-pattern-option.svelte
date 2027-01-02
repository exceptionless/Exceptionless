<script lang="ts">
    import { Checkbox } from '#comp/ui/checkbox/index.ts';
    import { Label } from '#comp/ui/label/index.ts';

    interface Props {
        checked: boolean;
        class?: string;
        pattern: string;
    }

    let { checked = $bindable(), class: className, pattern }: Props = $props();
    const id = $props.id();
</script>

<div class={['flex min-w-0 items-start gap-3', className]}>
    <Checkbox bind:checked aria-describedby={`${id}-description`} class="mt-0.5" {id} />
    <div class="min-w-0">
        <Label class="block leading-normal font-normal" for={id}>
            Also group every new message like <span class="font-mono text-xs wrap-anywhere">{pattern}</span>
        </Label>
        <p class="text-muted-foreground text-xs" id={`${id}-description`}>Names the stack after the pattern and adds a stacking rule to the project.</p>
    </div>
</div>
