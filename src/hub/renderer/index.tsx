// Phase 6: hub renderer entrypoint. The page is a hardened web origin (contextIsolation, no Node);
// it reaches the agent only over the token-authed localhost API the preload bridge points it at.
import React from 'react';
import { createRoot } from 'react-dom/client';
import App from './App';

const el = document.getElementById('root');
if (el) createRoot(el).render(<App />);
