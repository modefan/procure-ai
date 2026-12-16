import { DOCUMENT } from '@angular/common';
import { EnvironmentProviders, inject, provideAppInitializer } from '@angular/core';

export const VISIT_URL = '/bff/visit';

/** What only a person does on a page. Not `scroll`: a script's `scrollTo` fires a trusted one, and a person's scrolling starts with one of these. */
const PERSON_EVENTS = ['pointermove', 'pointerdown', 'touchstart', 'wheel', 'keydown'] as const;

/**
 * Tells the gateway once per page load that a person is using the site (the visitor statistics): at the first real tap, wheel turn, key press
 * or mouse movement. Sends the page first opened and the site the visitor came from; the gateway adds the rest. Nothing is kept in the
 * browser, and a failure is ignored: counting must never disturb a visitor.
 */
export function watchForVisitor(document: Document): void {
  const window = document.defaultView;
  if (!window) {
    return;
  }
  const visit = { path: window.location.pathname, referrer: document.referrer || null };
  const options = { passive: true, capture: true };

  const onPerson = (event: Event) => {
    if (!event.isTrusted) {
      return; // made by a script
    }
    for (const name of PERSON_EVENTS) {
      window.removeEventListener(name, onPerson, options);
    }
    sendVisit(window.navigator, visit);
  };
  for (const name of PERSON_EVENTS) {
    window.addEventListener(name, onPerson, options);
  }
}

/** `sendBeacon`: it does not wait, and still arrives when the visitor leaves at once. */
export function sendVisit(navigator: Navigator, visit: { path: string; referrer: string | null }): void {
  try {
    const body = JSON.stringify({ ...visit, automated: navigator.webdriver === true });
    navigator.sendBeacon?.(VISIT_URL, new Blob([body], { type: 'application/json' }));
  } catch {
    // Not counted.
  }
}

export function provideVisitSignal(): EnvironmentProviders {
  return provideAppInitializer(() => watchForVisitor(inject(DOCUMENT)));
}
