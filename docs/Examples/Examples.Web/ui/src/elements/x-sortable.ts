// begin-snippet: web-sortable
import { htmx, LeveeElement } from 'levee';
import Sortable from 'sortablejs';

/**
 * A list the reader reorders by dragging, around the list the server rendered inside a form: each drop sends the order
 * (the form's fields, as the list now holds them) with htmx, so what the server renders next is the order the reader made.
 */
export default class XSortable extends LeveeElement {
  protected connected(signal: AbortSignal): void {
    const list = this.querySelector('ul, ol');
    const form = this.closest('form');
    if (!(list instanceof HTMLElement) || form === null) return;
    const sortable = Sortable.create(list, { animation: 150, onEnd: () => htmx.trigger(form, 'sorted') });
    signal.addEventListener('abort', () => sortable.destroy());
  }
}

declare global {
  interface HTMLElementTagNameMap {
    'x-sortable': XSortable;
  }
}
// end-snippet
