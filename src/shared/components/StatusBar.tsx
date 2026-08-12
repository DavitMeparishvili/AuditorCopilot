import React from 'react';
import { useStore } from '../state/store';

const dot = (on: boolean, label: string): React.CSSProperties => ({
  display: 'inline-flex',
  alignItems: 'center',
  gap: 4,
  fontSize: 11,
  color: '#605E5C',
});

function Dot({ on, label }: { on: boolean; label: string }) {
  return (
    <span
      style={dot(on, label)}
      data-testid={`${label.toLowerCase()}-status`}
      title={`${label}: ${on ? 'online' : 'offline'}`}
    >
      <span
        style={{
          width: 8,
          height: 8,
          borderRadius: '50%',
          background: on ? '#107C10' : '#D83B01',
          display: 'inline-block',
        }}
        aria-hidden="true"
      />
      {label}
    </span>
  );
}

const barStyle: React.CSSProperties = {
  display: 'flex',
  gap: 12,
  padding: '6px 12px',
  background: '#F3F2F1',
  borderBottom: '1px solid #EDEBE9',
  flexShrink: 0,
};

export function StatusBar() {
  const { backendReachable, llmOnline } = useStore();
  return (
    <div style={barStyle} role="status" aria-live="polite">
      <Dot on={backendReachable} label="Backend" />
      <Dot on={llmOnline} label="AI" />
    </div>
  );
}
