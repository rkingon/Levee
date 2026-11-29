import { LeveeElement } from '../element.ts';

/**
 * Where focus goes after a swap, in the layout. A form answered 422 focuses its first field marked `aria-invalid="true"`,
 * whose error its description carries; otherwise the first `[data-focus]` the swap brought that wasn't on the page before
 * (a new step's heading), so a keyboard or a screen reader lands on what's new. A morph that keeps the same node doesn't
 * move focus again.
 */
export default class LeveeFocus extends LeveeElement {
  readonly #seen = new WeakSet<Element>();

  protected connected(): void {
    for (const element of document.querySelectorAll('[data-focus]')) this.#seen.add(element);
    this.on(document, 'htmx:afterSettle', (event) => {
      const target = event.detail.target;
      if (!(target instanceof Element)) return;
      const invalid = target.querySelector<HTMLElement>('[aria-invalid="true"]');
      if (invalid !== null && !target.contains(document.activeElement)) {
        invalid.focus();
        return;
      }
      for (const element of target.querySelectorAll<HTMLElement>('[data-focus]')) {
        if (this.#seen.has(element)) continue;
        this.#seen.add(element);
        element.focus({ preventScroll: false });
        return;
      }
    });
  }
}

declare global {
  interface HTMLElementTagNameMap {
    'levee-focus': LeveeFocus;
  }
}
