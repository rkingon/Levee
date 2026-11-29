import { LeveeElement } from 'levee';

/** Says hello in the output the server rendered for it. */
export default class XHello extends LeveeElement {
  protected connected(): void {
    const output = this.querySelector('output');
    if (output !== null) output.textContent = 'Hello from an element.';
  }
}

declare global {
  interface HTMLElementTagNameMap {
    'x-hello': XHello;
  }
}
