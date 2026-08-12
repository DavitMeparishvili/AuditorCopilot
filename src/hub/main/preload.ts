// Phase 6 (§4.2, D79). The Electron preload entrypoint: exposes ONLY the narrow bridge (built by the
// Electron-free buildBridge) on `window.acHub` via contextBridge. No Node, no remote module reaches the
// page. This file is the single place that touches electron in the preload; the logic is tested via
// preload-bridge.ts with a fake ipcRenderer.
import { contextBridge, ipcRenderer } from 'electron';
import { buildBridge } from './preload-bridge';

contextBridge.exposeInMainWorld('acHub', buildBridge(ipcRenderer));
