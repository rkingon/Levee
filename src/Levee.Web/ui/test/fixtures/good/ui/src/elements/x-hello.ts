import { LeveeElement } from 'levee';

export default class XHello extends LeveeElement {
  protected connected(): void {
    const output = this.querySelector('output');
    if (output !== null) output.textContent = 'hello';
  }
}
