// @auditorcopilot/shared — the single UI source consumed by both surfaces (§6.2, D71).
// `shared` imports NO Office.js, Electron, or Node — that is what lets the same component tree render
// in the add-in (single column) and the hub (three panes). The dependency rule is enforced in CI
// (tests/shared/noForbiddenImports.test.ts).

export * from './types';
export * from './theme/tokens';

// State
export { useStore } from './state/store';
export type { StatusMessage } from './state/store';
export { connectSignalR } from './state/signalr';
export type { SignalRHandlers } from './state/signalr';

// API (token-authed localhost client; identical seam in both surfaces)
export * from './api/client';

// Components
export { StatusBar } from './components/StatusBar';
export { ModelSwitcher } from './components/ModelSwitcher';
export { ModeToggle } from './components/ModeToggle';
export { OfflineBanner } from './components/OfflineBanner';
export { AnswerCard } from './components/AnswerCard';
export { SkillList } from './components/SkillList';
export { KeySettings } from './components/KeySettings';
export { ChatPanel } from './components/ChatPanel';
export type { ChatActions } from './components/ChatPanel';
export { DiffCard } from './components/DiffCard';
export type { DiffCardProps } from './components/DiffCard';
export { DiffCardList } from './components/DiffCardList';
export type { DiffCardListProps } from './components/DiffCardList';
