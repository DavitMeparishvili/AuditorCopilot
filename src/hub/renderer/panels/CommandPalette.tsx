// Phase 6 (§4.7, D77). Keyboard-first command palette. Ctrl/Cmd+K opens it; type to filter; Enter runs
// the focused command. Commands: new thread, switch thread, jump to audit log, toggle skill, switch
// preset, switch engagement. "An auditor who uses Cursor feels at home instantly."
import React, { useEffect, useMemo, useRef, useState } from 'react';
import { dark } from '@auditorcopilot/shared';

export interface Command {
  id: string;
  label: string;
  run: () => void;
}

export function CommandPalette({ commands }: { commands: Command[] }) {
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState('');
  const [cursor, setCursor] = useState(0);
  const inputRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && (e.key === 'k' || e.key === 'K')) {
        e.preventDefault();
        setOpen((o) => !o);
        setQuery('');
        setCursor(0);
      } else if (e.key === 'Escape') {
        setOpen(false);
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  useEffect(() => { if (open) inputRef.current?.focus(); }, [open]);

  const filtered = useMemo(
    () => commands.filter((c) => c.label.toLowerCase().includes(query.toLowerCase())),
    [commands, query],
  );

  if (!open) return null;

  const runAt = (i: number) => {
    const cmd = filtered[i];
    if (cmd) { cmd.run(); setOpen(false); }
  };

  const onInputKey = (e: React.KeyboardEvent) => {
    if (e.key === 'ArrowDown') { e.preventDefault(); setCursor((c) => Math.min(c + 1, filtered.length - 1)); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); setCursor((c) => Math.max(c - 1, 0)); }
    else if (e.key === 'Enter') { e.preventDefault(); runAt(cursor); }
  };

  return (
    <div
      data-testid="command-palette"
      style={{ position: 'fixed', inset: 0, background: 'rgba(0,0,0,0.4)', display: 'flex', justifyContent: 'center', alignItems: 'flex-start', paddingTop: 120, zIndex: 1000 }}
      onClick={() => setOpen(false)}
    >
      <div
        onClick={(e) => e.stopPropagation()}
        style={{ width: 520, background: dark.surface, border: `1px solid ${dark.border}`, borderRadius: 6, overflow: 'hidden', boxShadow: '0 8px 32px rgba(0,0,0,0.5)' }}
      >
        <input
          ref={inputRef}
          data-testid="command-palette-input"
          value={query}
          onChange={(e) => { setQuery(e.target.value); setCursor(0); }}
          onKeyDown={onInputKey}
          placeholder="Type a command…"
          style={{ width: '100%', boxSizing: 'border-box', padding: '12px 14px', background: dark.surface, color: dark.text, border: 'none', borderBottom: `1px solid ${dark.border}`, fontSize: 14, outline: 'none', fontFamily: dark.sans }}
        />
        <div style={{ maxHeight: 300, overflowY: 'auto' }}>
          {filtered.map((c, i) => (
            <div
              key={c.id}
              data-testid={`command-${c.id}`}
              onMouseEnter={() => setCursor(i)}
              onClick={() => runAt(i)}
              style={{ padding: '8px 14px', fontSize: 13, color: dark.text, background: i === cursor ? dark.surfaceAlt : 'transparent', cursor: 'pointer', fontFamily: dark.sans }}
            >
              {c.label}
            </div>
          ))}
          {filtered.length === 0 && <div style={{ padding: '8px 14px', fontSize: 13, color: dark.textMuted }}>No commands</div>}
        </div>
      </div>
    </div>
  );
}
