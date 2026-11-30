// begin-snippet: web-element
import { LeveeElement } from 'levee';

const units: readonly (readonly [Intl.RelativeTimeFormatUnit, number])[] = [['day', 86_400], ['hour', 3_600], ['minute', 60], ['second', 1]];

/** The time the server rendered, said relative to now ("3 minutes ago") while the page is open; the server's text without script. */
export default class XAgo extends LeveeElement {
  // It rewrites the server's text, so a morph that brings the list up to date leaves what it wrote.
  static override readonly owns = 'children';

  protected connected(): void {
    const time = this.querySelector('time');
    const at = Date.parse(time?.dateTime ?? '');
    if (time === null || Number.isNaN(at)) return;
    const relative = new Intl.RelativeTimeFormat(document.documentElement.lang, { numeric: 'auto' });
    const say = (): void => {
      const seconds = Math.round((at - Date.now()) / 1000);
      const [unit, size] = units.find(([, size]) => Math.abs(seconds) >= size) ?? ['second', 1];
      time.textContent = relative.format(Math.round(seconds / size), unit);
    };
    say();
    // Ends with the connection: a swap that takes the element away stops it.
    this.every(30_000, say);
  }
}

declare global {
  interface HTMLElementTagNameMap {
    'x-ago': XAgo;
  }
}
// end-snippet
