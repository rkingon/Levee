import { LeveeElement } from 'levee';

export default class AcmeTime extends LeveeElement {
  protected connected(): void {
    const time = this.querySelector('time');
    if (time !== null) time.textContent = new Date(time.dateTime).toLocaleString();
  }
}
