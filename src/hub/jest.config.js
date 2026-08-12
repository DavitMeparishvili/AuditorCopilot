/** @type {import('jest').Config} */
// Phase 6: the hub test suite. To avoid a second heavy install (and a real Electron), it reuses the
// add-in's node_modules (jest, ts-jest, jsdom, testing-library) — resolved by absolute path below —
// maps @auditorcopilot/shared to the sibling source, and mocks `electron`. ts-jest runs transpile-only
// (isolatedModules) so Electron/Node types are not required — the Electron-free contracts
// (bootstrap/lifecycle/preload-bridge/breakpoints) carry the real coverage.
const path = require('path');
const addinModules = path.resolve(process.cwd(), '../addin/node_modules');

module.exports = {
  testEnvironment: path.join(addinModules, 'jest-environment-jsdom'),
  rootDir: process.cwd(),
  roots: ['<rootDir>', '<rootDir>/../../tests/hub'],
  modulePaths: [addinModules],
  moduleNameMapper: {
    '\\.(css|html)$': '<rootDir>/../addin/__mocks__/fileMock.js',
    '^@auditorcopilot/shared$': '<rootDir>/../shared/index.ts',
    '^@auditorcopilot/shared/(.*)$': '<rootDir>/../shared/$1',
    '^electron$': '<rootDir>/../../tests/hub/__mocks__/electron.ts',
    // Pin a SINGLE copy of react/zustand/signalr — once the hub has its own node_modules (for the
    // Vite build), both the hub source and the sibling shared source must resolve to ONE react, or
    // hooks throw "Cannot read properties of null". Order matters: subpaths before the bare package.
    '^react/jsx-runtime$': path.join(addinModules, 'react/jsx-runtime'),
    '^react/jsx-dev-runtime$': path.join(addinModules, 'react/jsx-dev-runtime'),
    '^react-dom/client$': path.join(addinModules, 'react-dom/client'),
    '^react-dom$': path.join(addinModules, 'react-dom'),
    '^react$': path.join(addinModules, 'react'),
    '^zustand$': path.join(addinModules, 'zustand'),
    '^@microsoft/signalr$': path.join(addinModules, '@microsoft/signalr'),
  },
  transform: {
    '^.+\\.(ts|tsx)$': [
      path.join(addinModules, 'ts-jest'),
      {
        isolatedModules: true,
        tsconfig: {
          module: 'CommonJS',
          moduleResolution: 'node',
          jsx: 'react-jsx',
          esModuleInterop: true,
          skipLibCheck: true,
        },
      },
    ],
  },
  testMatch: ['<rootDir>/../../tests/hub/**/*.test.{ts,tsx}'],
};
