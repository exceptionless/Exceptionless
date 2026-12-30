import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, describe, expect, it, vi } from 'vitest';

import type { SavedView } from '../models';

import RenameViewDialog from './rename-view-dialog.svelte';

const errorsView = { id: 'view-1', name: 'Errors', slug: 'errors', view_type: 'events' } as SavedView;
const otherView = { id: 'view-2', name: 'Other errors', slug: 'other', view_type: 'events' } as SavedView;

describe('RenameViewDialog', () => {
    afterEach(async () => {
        cleanup();
        // Bits UI defers body-scroll restoration by 24 ms after an overlay unmounts.
        await new Promise((resolve) => window.setTimeout(resolve, 30));
    });

    function renderDialog(props: { open?: boolean; saving?: boolean; slug?: string } = {}) {
        const onClose = vi.fn();
        const onRename = vi.fn(async () => undefined);
        const { rerender } = render(RenameViewDialog, {
            name: errorsView.name,
            onClose,
            onRename,
            open: true,
            savedViews: [errorsView, otherView],
            saving: false,
            slug: 'errors',
            viewId: errorsView.id,
            ...props
        });
        return { onClose, onRename, rerender };
    }

    function enter(label: string, value: string): Promise<boolean> {
        return fireEvent.input(screen.getByLabelText(label), { target: { value } });
    }

    function submit(): Promise<boolean> {
        // The Rename button is disabled while a field is invalid, but Enter can still submit the form.
        return fireEvent.submit(screen.getByLabelText('Name').closest('form')!);
    }

    it('saves the trimmed name with a URL name made from it', async () => {
        // Arrange
        const { onRename } = renderDialog();
        await enter('Name', '  New Failures! ');

        // Act
        await submit();

        // Assert
        expect(onRename).toHaveBeenCalledExactlyOnceWith('New Failures!', 'new-failures');
    });

    it('makes the URL name from the name when the view has none', () => {
        // Arrange
        const props = { slug: undefined };

        // Act
        renderDialog(props);

        // Assert
        expect(screen.getByLabelText('URL name')).toHaveValue('errors');
    });

    it('keeps a typed URL name, in URL form, when the name changes afterwards', async () => {
        // Arrange
        const { onRename } = renderDialog();
        await enter('URL name', 'My Failures');
        await enter('Name', 'Failures');

        // Act
        await submit();

        // Assert
        expect(onRename).toHaveBeenCalledExactlyOnceWith('Failures', 'my-failures');
    });

    it.each([
        { error: 'Name is required.', label: 'Name', reason: 'an empty name', value: '  ' },
        { error: 'Name cannot exceed 100 characters.', label: 'Name', reason: 'a long name', value: 'a'.repeat(101) },
        { error: 'A saved view named "Other errors" already exists.', label: 'Name', reason: 'the name of another view', value: 'other ERRORS' },
        {
            error: 'URL name is required. Use at least one letter or number.',
            label: 'URL name',
            reason: 'a URL name without letters or numbers',
            value: '!'
        },
        { error: 'URL name cannot exceed 100 characters.', label: 'URL name', reason: 'a long URL name', value: 'a'.repeat(101) },
        { error: 'URL name cannot look like an event or stack id.', label: 'URL name', reason: 'a URL name like an ID', value: 'a'.repeat(24) },
        { error: 'A saved view with the URL name "other" already exists.', label: 'URL name', reason: 'the URL name of another view', value: 'other' }
    ])('explains why it does not save $reason', async ({ error, label, value }) => {
        // Arrange
        const { onRename } = renderDialog();
        await enter(label, value);

        // Act
        await submit();

        // Assert
        expect(screen.getByLabelText(label)).toHaveAccessibleDescription(error);
        expect(screen.getByRole('button', { name: 'Rename' })).toBeDisabled();
        expect(onRename).not.toHaveBeenCalled();
    });

    it('does not save again while a rename is being saved', async () => {
        // Arrange
        const { onRename } = renderDialog({ saving: true });

        // Act
        await submit();

        // Assert
        expect(screen.getByRole('button', { name: 'Saving...' })).toBeDisabled();
        expect(onRename).not.toHaveBeenCalled();
    });

    it('drops the entered values when it is opened again', async () => {
        // Arrange
        const { rerender } = renderDialog();
        await enter('Name', 'Failures');
        await enter('URL name', 'custom');
        await rerender({ open: false });

        // Act
        await rerender({ open: true });

        // Assert
        expect(screen.getByLabelText('Name')).toHaveValue('Errors');
        expect(screen.getByLabelText('URL name')).toHaveValue('errors');
    });

    it('closes without saving on Cancel', async () => {
        // Arrange
        const { onClose, onRename } = renderDialog();

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));

        // Assert
        expect(onClose).toHaveBeenCalledOnce();
        expect(onRename).not.toHaveBeenCalled();
    });
});
