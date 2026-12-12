// begin-snippet: web-chart
import { BarController, BarElement, CategoryScale, Chart, LinearScale } from 'chart.js';
import { htmx, LeveeElement } from 'levee';

interface Point {
  readonly label: string;
  readonly value: number;
}

const points = (element: HTMLElement): readonly Point[] => JSON.parse(element.dataset['points'] ?? '[]') as Point[];

/** A bar chart of the points the server rendered in data-points, drawn by Chart.js on the canvas the server rendered. */
export default class XChart extends LeveeElement {
  // Chart.js sizes and draws the canvas: a morph that brings the page up to date leaves it, and brings data-points instead.
  static override readonly owns = 'children';

  static readonly observedAttributes = ['data-points'];

  #chart: Chart<'bar'> | null = null;

  protected connected(signal: AbortSignal): void {
    // Chart.js's registry is global and registering again changes nothing, so it's done as the element starts, never at
    // the module's top level (LEVEE028).
    Chart.register(BarController, BarElement, CategoryScale, LinearScale);
    const canvas = this.querySelector('canvas');
    if (canvas === null) return;
    const drawn = points(this);
    const chart = new Chart(canvas, {
      type: 'bar',
      data: { labels: drawn.map((p) => p.label), datasets: [{ data: drawn.map((p) => p.value) }] },
      options: { animation: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? false : {} },
    });
    this.#chart = chart;
    signal.addEventListener('abort', () => {
      chart.destroy();
      this.#chart = null;
    });
    // begin-snippet: web-region-refreshed-from-the-page
    // Back on the tab, the region the chart is in fetches what changed while it was hidden, morphing in newer points.
    this.on(document, 'visibilitychange', () => {
      if (document.visibilityState === 'visible') htmx.trigger(this, 'levee:refresh');
    });
    // end-snippet
  }

  /** The server's newer points, from a morph: the same chart, redrawn. */
  attributeChangedCallback(): void {
    const chart = this.#chart;
    if (chart === null) return;
    const drawn = points(this);
    chart.data.labels = drawn.map((p) => p.label);
    const [series] = chart.data.datasets;
    if (series !== undefined) series.data = drawn.map((p) => p.value);
    chart.update();
  }
}
// end-snippet
