import { LeveeElement } from '../element.ts';
import { whereFocusGoes } from '../focus.ts';

/**
 * Where focus goes after a swap, in the layout. A form answered 422 focuses its first field marked `aria-invalid="true"`,
 * whose error its description carries; otherwise the first `[data-focus]` the swap brought that wasn't on the page before
 * (a new step's heading), so a keyboard or a screen reader lands on what's new. A morph that keeps the same node doesn't
 * move focus again.
 */
export default class LeveeFocus extends LeveeElement {
  readonly #seen = new WeakSet<object>();

  protected connected(): void {
    for (const element of document.querySelectorAll('[data-focus]')) this.#seen.add(element);
    // htmx settles each element a swap brought, each with the swap's one detail: focus moves once per swap.
    const moved = new WeakSet<object>();
    this.on(document, 'htmx:afterSettle', (event) => {
      // The element settled, never detail.target: a form that replaced itself (outerHTML) is the new one, its target the old.
      const settled = event.target;
      if (!(settled instanceof HTMLElement) || moved.has(event.detail)) return;
      const next = whereFocusGoes(settled, document.activeElement, this.#seen);
      if (next === null) return;
      moved.add(event.detail);
      next.focus();
    });
  }
}

declare global {
  interface HTMLElementTagNameMap {
    'levee-focus': LeveeFocus;
  }
}
