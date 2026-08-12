// Phase 6 (§4.9, D72/D73, T-612). The backend outlives the hub: closing the window NEVER stops the
// backend; the ONLY stop is the tray "Quit Auditor Copilot (stop agent)". There is no before-quit kill.
import { wireLifecycle, type AppLike } from '../../src/hub/main/lifecycle';
import { buildTrayMenuTemplate, QUIT_LABEL } from '../../src/hub/main/tray';

function fakeApp(): AppLike & { onCalls: string[] } {
  const onCalls: string[] = [];
  return {
    onCalls,
    on: (e: string) => { onCalls.push(e); },
    quit: jest.fn(),
    requestSingleInstanceLock: () => true,
  };
}

describe('backend survives hub close', () => {
  it('window close does NOT stop the backend; no before-quit kill hook is registered', () => {
    const app = fakeApp();
    const stopBackend = jest.fn();
    const lc = wireLifecycle({ app, stopBackend, focusExistingWindow: jest.fn() });

    lc.onWindowClose();
    expect(stopBackend).not.toHaveBeenCalled();
    expect(lc.registeredBeforeQuitKill).toBe(false);
    expect(app.onCalls).not.toContain('before-quit'); // the absence is the contract (D72)
  });

  it('tray "Quit" DOES stop the backend, then quits the hub', async () => {
    const app = fakeApp();
    const stopBackend = jest.fn(async () => {});
    const lc = wireLifecycle({ app, stopBackend, focusExistingWindow: jest.fn() });

    await lc.quitAndStopBackend();
    expect(stopBackend).toHaveBeenCalledTimes(1);
    expect(app.quit).toHaveBeenCalledTimes(1);
  });

  it('the tray menu exposes the locked "Quit Auditor Copilot (stop agent)" wired to the same stop', async () => {
    const quitAndStopBackend = jest.fn(async () => {});
    const template = buildTrayMenuTemplate({ showHub: jest.fn(), quitAndStopBackend });

    const quitItem = template.find((i) => i.label === QUIT_LABEL);
    expect(quitItem).toBeDefined();
    quitItem!.click();
    expect(quitAndStopBackend).toHaveBeenCalledTimes(1);
  });
});
