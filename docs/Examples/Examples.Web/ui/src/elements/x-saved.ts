// begin-snippet: web-event-element
import { LeveeElement } from 'levee';

/** Says what the last save wrote: the note-saved event a response raises, its detail typed by the build from NoteSaved. */
export default class XSaved extends LeveeElement {
  protected connected(): void {
    const output = this.querySelector('output');
    if (output === null) return;
    this.on(document, 'note-saved', (event) => {
      const at = new Date(event.detail.at);
      output.textContent = `Saved "${event.detail.text}" at ${at.toLocaleTimeString(document.documentElement.lang)}.`;
    });
  }
}

declare global {
  interface HTMLElementTagNameMap {
    'x-saved': XSaved;
  }
}
// end-snippet
