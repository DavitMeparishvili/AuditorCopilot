import '@testing-library/jest-dom';

// Mock Office global — Excel context is ready immediately in tests
(global as any).Office = {
  onReady: (cb: (info: { host: any; platform: any }) => void) => {
    cb({ host: 'Excel', platform: 'PC' });
    return Promise.resolve({ host: 'Excel', platform: 'PC' });
  },
  context: {
    document: {
      url: 'https://localhost:47810/test/WP.xlsx',
    },
  },
  HostType: { Excel: 'Excel' },
  PlatformType: { PC: 'PC' },
};

(global as any).Excel = {
  run: jest.fn(),
};
