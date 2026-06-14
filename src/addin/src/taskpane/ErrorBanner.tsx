import React from 'react';

interface Props {
  message: string;
  onDismiss?: () => void;
}

const styles: Record<string, React.CSSProperties> = {
  banner: {
    background: '#FFF4CE',
    border: '1px solid #E8A200',
    borderRadius: 4,
    padding: '8px 12px',
    margin: '8px 0',
    display: 'flex',
    alignItems: 'flex-start',
    gap: 8,
  },
  msg: { flex: 1, color: '#323130', lineHeight: 1.4 },
  dismiss: {
    background: 'none',
    border: 'none',
    cursor: 'pointer',
    color: '#605E5C',
    fontSize: 16,
    lineHeight: 1,
    padding: 0,
  },
};

export function ErrorBanner({ message, onDismiss }: Props) {
  return (
    <div style={styles.banner} role="alert">
      <span style={styles.msg}>{message}</span>
      {onDismiss && (
        <button style={styles.dismiss} onClick={onDismiss} aria-label="Dismiss">
          ✕
        </button>
      )}
    </div>
  );
}
