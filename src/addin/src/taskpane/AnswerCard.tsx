import React, { useState } from 'react';
import { useStore } from '../store/useStore';
import type { AnswerCitation } from '../types';

const s: Record<string, React.CSSProperties> = {
  card: { border: '1px solid #EDEBE9', borderRadius: 4, padding: 12, margin: '8px 12px', background: '#fff' },
  title: { fontSize: 13, fontWeight: 600, color: '#323130', marginBottom: 8 },
  body: { fontSize: 13, color: '#201F1E', lineHeight: 1.4, whiteSpace: 'pre-wrap' },
  sourcesTitle: { fontSize: 12, fontWeight: 600, color: '#323130', marginTop: 10, marginBottom: 4 },
  citation: { fontSize: 12, padding: '3px 0', borderTop: '1px solid #F3F2F1' },
  citationHead: { display: 'flex', alignItems: 'center', gap: 6, cursor: 'pointer' },
  tierEng: { fontSize: 10, color: '#0078D4', border: '1px solid #0078D4', borderRadius: 2, padding: '0 4px' },
  tierGlobal: { fontSize: 10, color: '#5C2D91', border: '1px solid #5C2D91', borderRadius: 2, padding: '0 4px' },
  cite: { flex: 1, color: '#323130' },
  view: { color: '#0078D4', fontSize: 11, textDecoration: 'underline' },
  snippet: { fontSize: 11, color: '#605E5C', fontStyle: 'italic', margin: '4px 0 0 8px', whiteSpace: 'pre-wrap' },
  warn: { color: '#A4262C', fontSize: 11, marginTop: 10, fontWeight: 600 },
  susp: { color: '#A4262C', fontSize: 10, marginLeft: 4 },
};

function Citation({ c, index }: { c: AnswerCitation; index: number }) {
  const [open, setOpen] = useState(false);
  return (
    <div style={s.citation} data-testid={`answer-citation-${index}`}>
      <div style={s.citationHead} onClick={() => setOpen((o) => !o)}>
        <span style={c.tier === 'global' ? s.tierGlobal : s.tierEng}>{c.tier}</span>
        <span style={s.cite}>
          {c.file} · p.{c.page}{c.heading ? ` · ${c.heading}` : ''}
          {c.suspicious && <span style={s.susp} data-testid={`citation-suspicious-${index}`}>⚠</span>}
        </span>
        <span style={s.view}>{open ? 'hide' : 'view'}</span>
      </div>
      {open && <div style={s.snippet} data-testid={`citation-snippet-${index}`}>&ldquo;{c.snippet}&rdquo;</div>}
    </div>
  );
}

export function AnswerCard() {
  const answer = useStore((st) => st.answer);
  if (!answer) return null;

  return (
    <div style={s.card} data-testid="answer-card">
      <div style={s.title}>Answer</div>
      <div style={s.body} data-testid="answer-text">{answer.answerText}</div>

      <div style={s.sourcesTitle} data-testid="answer-sources">Sources ({answer.citations.length})</div>
      {answer.citations.map((c, i) => (
        <Citation key={c.chunkId + i} c={c} index={i} />
      ))}

      {answer.anySuspicious && (
        <div style={s.warn} data-testid="answer-injection-warning">
          ⚠ A cited source contains instruction-like text — verify carefully.
        </div>
      )}
    </div>
  );
}
