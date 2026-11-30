import type { Problem } from '../index.ts';
import { LeveeElement } from '../element.ts';

/**
 * What the page shows when a request fails, in the layout: a response refused (anything 4xx or 5xx but a form's 422), no
 * answer at all, or a live page's stream closed for good. Its `[data-failure]` is shown, its `[data-slot="message"]` the
 * problem's detail (or the text the server rendered there, for a failure that isn't Levee's), `[data-slot="trace"]` its
 * trace; `[data-dismiss]` hides it again.
 *
 *     <levee-failure>
 *       <div data-failure hidden role="alert"><p data-slot="message">Something went wrong. Try again.</p>
 *         <small data-slot="trace"></small><button data-dismiss>×</button></div>
 *     </levee-failure>
 */
export default class LeveeFailure extends LeveeElement {
  #fallback = '';

  protected connected(): void {
    this.#fallback = this.querySelector('[data-slot="message"]')?.textContent ?? '';
    this.on(document, 'htmx:responseError', (event) => this.#show(read(event.detail.xhr)));
    this.on(document, 'htmx:sendError', () => this.#show(null));
    this.on(document, 'htmx:timeout', () => this.#show(null));
    this.on(document, 'levee:failed', (event) => this.#show(event.detail));
    this.on(this, 'click', (event) => {
      if (event.target instanceof Element && event.target.closest('[data-dismiss]') !== null) this.querySelector<HTMLElement>('[data-failure]')?.setAttribute('hidden', '');
    });
  }

  #show(problem: Problem | null): void {
    const failure = this.querySelector<HTMLElement>('[data-failure]');
    if (failure === null) return;
    const message = failure.querySelector('[data-slot="message"]');
    if (message !== null) message.textContent = problem?.detail ?? this.#fallback;
    const trace = failure.querySelector('[data-slot="trace"]');
    if (trace !== null) trace.textContent = problem?.trace ?? '';
    failure.removeAttribute('hidden');
  }
}

/** The problem a response carries, when it's one. */
function read(xhr: XMLHttpRequest): Problem | null {
  if (!(xhr.getResponseHeader('Content-Type') ?? '').includes('problem+json')) return null;
  try {
    return JSON.parse(xhr.responseText) as Problem;
  } catch {
    return null;
  }
}

declare global {
  interface HTMLElementTagNameMap {
    'levee-failure': LeveeFailure;
  }
}
