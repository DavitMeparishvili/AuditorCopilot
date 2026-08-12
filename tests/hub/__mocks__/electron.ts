// Phase 6: a minimal `electron` mock so any accidental import in a tested module resolves without a real
// Electron install. The hub's tested logic is deliberately Electron-free (bootstrap/lifecycle/
// preload-bridge/breakpoints); this mock exists only as a safety net for the security/preload tests.
export const contextBridge = {
  exposeInMainWorld: jest.fn(),
};

export const ipcRenderer = {
  invoke: jest.fn(),
  on: jest.fn(),
  removeListener: jest.fn(),
};

export const app = {
  on: jest.fn(),
  quit: jest.fn(),
  requestSingleInstanceLock: jest.fn(() => true),
  whenReady: jest.fn(() => Promise.resolve()),
  getPath: jest.fn(() => '/tmp'),
};

export const ipcMain = { handle: jest.fn() };
export const dialog = { showOpenDialog: jest.fn(async () => ({ canceled: true, filePaths: [] })) };
export class BrowserWindow {}
export class Tray { setToolTip() {} setContextMenu() {} }
export const Menu = { buildFromTemplate: jest.fn((t: unknown) => t) };
export const nativeImage = { createEmpty: jest.fn(() => ({})) };

export default { contextBridge, ipcRenderer, app, ipcMain, dialog, BrowserWindow, Tray, Menu, nativeImage };
