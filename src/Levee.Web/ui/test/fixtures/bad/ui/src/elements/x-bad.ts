import { LeveeElement } from 'levee';

document.addEventListener('click', () => undefined);

export default class XBad extends LeveeElement {
  protected connected(): void {
    this.innerHTML = '<b>bad</b>';
  }
}
