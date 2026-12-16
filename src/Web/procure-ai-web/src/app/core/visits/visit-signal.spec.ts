import { sendVisit, VISIT_URL, watchForVisitor } from './visit-signal';

describe('visit signal', () => {
  /** A window that records its listeners, so the test can deliver trusted events (jsdom's are never trusted). */
  function fakePage(webdriver = false) {
    const listeners = new Map<string, (event: Event) => void>();
    const sendBeacon = vi.fn().mockReturnValue(true);
    const window = {
      location: { pathname: '/demos/procurement' },
      navigator: { sendBeacon, webdriver },
      addEventListener: (name: string, listener: (event: Event) => void) => listeners.set(name, listener),
      removeEventListener: (name: string) => listeners.delete(name),
    };
    const document = { defaultView: window, referrer: 'https://github.com/' } as unknown as Document;
    const fire = (name: string, isTrusted = true) => listeners.get(name)?.({ isTrusted } as Event);
    return { document, sendBeacon, fire, listeners, window };
  }

  it('sends nothing for a page that is only loaded, or for events a script makes', () => {
    const page = fakePage();
    watchForVisitor(page.document);
    page.fire('wheel', false);
    expect(page.sendBeacon).not.toHaveBeenCalled();
  });

  it('sends one visit at the first real movement, however much follows', async () => {
    const page = fakePage();
    watchForVisitor(page.document);
    page.fire('wheel');
    page.fire('pointermove');

    expect(page.sendBeacon).toHaveBeenCalledTimes(1);
    expect(page.listeners.size).toBe(0);
    const [url, blob] = page.sendBeacon.mock.calls[0] as [string, Blob];
    expect(url).toBe(VISIT_URL);
    expect(blob.type).toBe('application/json');
    expect(JSON.parse(await blob.text())).toEqual({ path: '/demos/procurement', referrer: 'https://github.com/', automated: false });
  });

  it('says so when a script drives the browser, and never throws', async () => {
    const page = fakePage(true);
    watchForVisitor(page.document);
    page.fire('keydown');
    expect(JSON.parse(await (page.sendBeacon.mock.calls[0][1] as Blob).text()).automated).toBe(true);

    const broken = { sendBeacon: () => { throw new Error('blocked'); } } as unknown as Navigator;
    expect(() => sendVisit(broken, { path: '/', referrer: null })).not.toThrow();
  });
});
