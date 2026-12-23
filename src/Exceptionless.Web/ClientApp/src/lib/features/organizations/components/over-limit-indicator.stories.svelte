<script module lang="ts">
    import { defineMeta } from '@storybook/sveltekit';

    import OverLimitIndicator from './over-limit-indicator.svelte';

    const { Story } = defineMeta({
        argTypes: {
            isOverLimit: {
                control: {
                    type: 'boolean'
                }
            }
        },
        component: OverLimitIndicator,
        tags: ['autodocs'],
        title: 'Components/Organizations/OverLimitIndicator'
    });
</script>

<Story
    name="Over Limit"
    args={{
        isOverLimit: true
    }}
/>
<Story
    name="Not Over Limit"
    args={{
        isOverLimit: false
    }}
/>
