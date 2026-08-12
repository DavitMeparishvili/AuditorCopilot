// Phase 6 (§4.7, D77, T-623). Keyboard-first: Ctrl/Cmd+K opens the palette; typing filters; Enter runs
// the focused command (e.g. switch threads / jump to the audit log) without the mouse.
import React from 'react';
import { render, fireEvent, act } from '@testing-library/react';
import { CommandPalette, type Command } from '../../src/hub/renderer/panels/CommandPalette';

function setup() {
  const ran: string[] = [];
  const commands: Command[] = [
    { id: 'new-thread', label: 'New thread', run: () => ran.push('new-thread') },
    { id: 'jump-audit', label: 'Jump to audit log', run: () => ran.push('jump-audit') },
    { id: 'switch-thread', label: 'Switch thread', run: () => ran.push('switch-thread') },
  ];
  const utils = render(<CommandPalette commands={commands} />);
  return { ...utils, ran };
}

it('opens on Ctrl+K and is hidden by default', () => {
  const { queryByTestId } = setup();
  expect(queryByTestId('command-palette')).toBeNull();
  act(() => { fireEvent.keyDown(window, { key: 'k', ctrlKey: true }); });
  expect(queryByTestId('command-palette')).not.toBeNull();
});

it('also opens on Cmd+K (macOS)', () => {
  const { queryByTestId } = setup();
  act(() => { fireEvent.keyDown(window, { key: 'k', metaKey: true }); });
  expect(queryByTestId('command-palette')).not.toBeNull();
});

it('filters by query and runs the focused command on Enter (jump to audit log)', () => {
  const { getByTestId, queryByTestId, ran } = setup();
  act(() => { fireEvent.keyDown(window, { key: 'k', ctrlKey: true }); });

  const input = getByTestId('command-palette-input');
  fireEvent.change(input, { target: { value: 'audit' } });
  fireEvent.keyDown(input, { key: 'Enter' });

  expect(ran).toEqual(['jump-audit']);
  // Running a command closes the palette.
  expect(queryByTestId('command-palette')).toBeNull();
});

it('Escape closes the palette', () => {
  const { getByTestId, queryByTestId } = setup();
  act(() => { fireEvent.keyDown(window, { key: 'k', ctrlKey: true }); });
  expect(getByTestId('command-palette')).not.toBeNull();
  act(() => { fireEvent.keyDown(window, { key: 'Escape' }); });
  expect(queryByTestId('command-palette')).toBeNull();
});
