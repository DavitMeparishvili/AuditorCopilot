/** @type {import('jest').Config} */
module.exports = {
  testEnvironment: 'jsdom',
  setupFilesAfterEnv: ['<rootDir>/jest.setup.ts'],
  // Phase 6 (§3, D71): resolve bare imports (react, zustand, @microsoft/signalr) made by the sibling
  // @auditorcopilot/shared source from the add-in's own node_modules.
  modulePaths: ['<rootDir>/node_modules'],
  moduleNameMapper: {
    '\\.css$': '<rootDir>/__mocks__/fileMock.js',
    // @auditorcopilot/shared is a sibling source package (no build step) consumed unchanged (D71).
    '^@auditorcopilot/shared$': '<rootDir>/../shared/index.ts',
    '^@auditorcopilot/shared/(.*)$': '<rootDir>/../shared/$1',
  },
  transform: {
    '^.+\\.(ts|tsx)$': [
      'ts-jest',
      {
        tsconfig: {
          module: 'CommonJS',
          moduleResolution: 'node',
          jsx: 'react-jsx',
          strict: true,
          skipLibCheck: true,
          esModuleInterop: true,
          types: ['office-js', 'jest', 'node', '@testing-library/jest-dom'],
          // Phase 6 (D71): let the TS type-checker resolve @auditorcopilot/shared to the sibling source
          // (jest's moduleNameMapper handles runtime; this handles type resolution).
          baseUrl: '.',
          paths: {
            '@auditorcopilot/shared': ['../shared/index.ts'],
            '@auditorcopilot/shared/*': ['../shared/*'],
            // The sibling shared source resolves its bare deps' TYPES from the add-in's node_modules
            // (jest resolves the runtime JS via modulePaths; tsconfig paths only steer type-checking).
            'react': ['node_modules/@types/react'],
            'react/jsx-runtime': ['node_modules/@types/react/jsx-runtime'],
            'react-dom': ['node_modules/@types/react-dom'],
            'zustand': ['node_modules/zustand'],
            '@microsoft/signalr': ['node_modules/@microsoft/signalr'],
          },
        },
      },
    ],
  },
  testMatch: ['**/__tests__/**/*.test.{ts,tsx}'],
  collectCoverageFrom: ['src/**/*.{ts,tsx}', '!src/taskpane/index.tsx'],
};
