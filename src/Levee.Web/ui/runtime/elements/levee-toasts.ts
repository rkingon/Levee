import { LeveeElement } from '../element.ts';

/**
 * The page's toasts, in the layout. A response's `Response.Trigger(LeveeEvents.Toast, new ToastDetail("Saved."))` fires `levee:toast` where the request came
 * from, anywhere on the page, so this listens on the document. Each toast is its `<template>` cloned into `[data-toasts]`,
 * the message its `[data-slot="message"]`'s text; `[data-dismiss]` removes one, and each leaves after `data-lifetime` ms.
 *
 *     <levee-toasts data-lifetime="5000">
 *       <ol data-toasts aria-live="polite"></ol>
 *       <template><li data-toast role="status"><span data-slot="message"></span><button data-dismiss>×</button></li></template>
 *     </levee-toasts>
 */
export default class LeveeToasts extends LeveeElement {
  protected connected(): void {
    this.on(document, 'levee:toast', (event) => this.#show(event.detail));
    this.on(this, 'click', (event) => {
      if (event.target instanceof Element) event.target.closest('[data-dismiss]')?.closest('[data-toast]')?.remove();
    });
  }

  #show(detail: { message?: unknown; kind?: unknown } | null): void {
    const template = this.querySelector('template');
    const list = this.querySelector('[data-toasts]');
    if (typeof detail?.message !== 'string' || template === null || list === null) return;
    const toast = template.content.firstElementChild?.cloneNode(true);
    if (!(toast instanceof Element)) return;
    const slot = toast.querySelector('[data-slot="message"]');
    if (slot !== null) slot.textContent = detail.message;
    if (typeof detail.kind === 'string') toast.setAttribute('data-kind', detail.kind);
    list.append(toast);
    const lifetime = Number(this.dataset['lifetime'] ?? 5000);
    if (lifetime > 0) this.later(lifetime, () => toast.remove());
  }
}

declare global {
  interface HTMLElementTagNameMap {
    'levee-toasts': LeveeToasts;
  }
}
