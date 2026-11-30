import { LeveeElement } from 'levee';

/** Says hello in the output the server rendered for it, and then what the last save said (an HxEvent, typed by the build). */
export default class XHello extends LeveeElement {
  protected connected(): void {
    const output = this.querySelector('output');
    if (output === null) return;
    output.textContent = 'Hello from an element.';
    this.on(document, 'note-saved', (event) => {
      const words: number = event.detail.words;
      const tags: readonly string[] = event.detail.tags;
      output.textContent = `Saved "${event.detail.text}": ${words} words, ${tags.join(', ')}, by ${event.detail.by?.name ?? 'someone'}.`;
    });
  }
}

declare global {
  interface HTMLElementTagNameMap {
    'x-hello': XHello;
  }
}
