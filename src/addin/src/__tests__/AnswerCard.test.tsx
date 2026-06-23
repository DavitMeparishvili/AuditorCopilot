import React from 'react';
import { render, screen, fireEvent } from '@testing-library/react';
import { AnswerCard } from '../taskpane/AnswerCard';
import { useStore } from '../store/useStore';
import type { Answer } from '../types';

const ANSWER: Answer = {
  runId: 'r1',
  answerText: 'Yes. The lease permits early termination under clause 4.2 with 90 days notice.',
  anySuspicious: true,
  citations: [
    { chunkId: 'c1', file: 'lease.pdf', page: 4, tier: 'engagement', heading: '4.2', snippet: 'the Lessee may terminate this Lease', suspicious: false },
    { chunkId: 'c2', file: 'ifrs16_policy.pdf', page: 2, tier: 'global', heading: '3', snippet: 'a lessee break option is reassessed', suspicious: true },
  ],
};

beforeEach(() => useStore.getState().resetRun());

describe('AnswerCard', () => {
  it('renders nothing when there is no answer', () => {
    const { container } = render(<AnswerCard />);
    expect(container.firstChild).toBeNull();
  });

  it('renders the answer text and tiered citations', () => {
    useStore.getState().setAnswer(ANSWER);
    render(<AnswerCard />);
    expect(screen.getByTestId('answer-text').textContent).toContain('clause 4.2');
    expect(screen.getByTestId('answer-sources').textContent).toContain('2');
    expect(screen.getByText('engagement')).toBeInTheDocument();
    expect(screen.getByText('global')).toBeInTheDocument();
  });

  it('expands a citation snippet on click', () => {
    useStore.getState().setAnswer(ANSWER);
    render(<AnswerCard />);
    expect(screen.queryByTestId('citation-snippet-0')).toBeNull();
    fireEvent.click(screen.getByTestId('answer-citation-0').firstChild as Element);
    expect(screen.getByTestId('citation-snippet-0').textContent).toContain('Lessee may terminate');
  });

  it('shows the injection warning banner when any source is suspicious', () => {
    useStore.getState().setAnswer(ANSWER);
    render(<AnswerCard />);
    expect(screen.getByTestId('answer-injection-warning').textContent).toContain('verify carefully');
  });

  it('renders no warning banner when nothing is suspicious', () => {
    useStore.getState().setAnswer({ ...ANSWER, anySuspicious: false });
    render(<AnswerCard />);
    expect(screen.queryByTestId('answer-injection-warning')).toBeNull();
  });
});
