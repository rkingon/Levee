// begin-snippet: web-island
import { LeveeElement } from 'levee';
import { h, render } from 'preact';
import { useState } from 'preact/hooks';

interface Props {
  readonly initial: readonly string[];
  readonly changed: (paragraphs: readonly string[]) => void;
}

/** The island's own model: paragraphs the reader adds and edits, held in the browser as they type. */
function Paragraphs({ initial, changed }: Props) {
  const [paragraphs, setParagraphs] = useState(initial);
  const update = (next: readonly string[]): void => {
    setParagraphs(next);
    changed(next);
  };
  return h('div', { class: 'flex flex-col gap-2' }, [
    ...paragraphs.map((text, index) =>
      h('textarea', {
        key: index,
        value: text,
        'aria-label': `Paragraph ${index + 1}`,
        class: 'rounded-control border border-input bg-background p-2',
        onInput: (event) => update(paragraphs.map((p, i) => (i === index ? (event.currentTarget as HTMLTextAreaElement).value : p))),
      }),
    ),
    h('button', { type: 'button', class: 'self-start text-sm text-primary', onClick: () => update([...paragraphs, '']) }, 'Add a paragraph'),
  ]);
}

/**
 * An island: a screen whose every keystroke changes a model the browser holds, rendered by Preact into the children the
 * element owns. It starts from the field the server rendered, writes back to it, and the form it's in saves it with htmx.
 */
export default class XEditor extends LeveeElement {
  // Preact renders what's inside, so a morph that brings the page up to date leaves it as the reader has it.
  static override readonly owns = 'children';

  protected connected(signal: AbortSignal): void {
    const field = this.querySelector('textarea[name]');
    const island = this.querySelector<HTMLElement>('[data-island]');
    if (!(field instanceof HTMLTextAreaElement) || island === null) return;
    field.hidden = true;
    const changed = (paragraphs: readonly string[]): void => {
      field.value = paragraphs.join('\n\n');
    };
    render(h(Paragraphs, { initial: field.value.split(/\n{2,}/), changed }), island);
    // Unmounted with the connection: a swap that takes the element away ends the island with it.
    signal.addEventListener('abort', () => render(null, island));
  }
}

declare global {
  interface HTMLElementTagNameMap {
    'x-editor': XEditor;
  }
}
// end-snippet
