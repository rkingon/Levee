import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import { runnerImport } from 'vite';

const { module: focus } = await runnerImport(new URL('../runtime/focus.ts', import.meta.url).pathname, { configFile: false, logLevel: 'silent' });

/** An element as much as whereFocusGoes reads of one: its attributes, its children, whether it's on the page. */
class Node {
  constructor(name, attributes = {}, children = []) {
    this.name = name;
    this.attributes = attributes;
    this.children = children;
    this.isConnected = true;
  }

  matches(selector) {
    const [, attribute, value] = /^\[([\w-]+)(?:="([^"]*)")?\]$/.exec(selector);
    return attribute in this.attributes && (value === undefined || this.attributes[attribute] === value);
  }

  *descendants() {
    for (const child of this.children) {
      yield child;
      yield* child.descendants();
    }
  }

  querySelectorAll(selector) {
    return [...this.descendants()].filter((node) => node.matches(selector));
  }

  contains(other) {
    return other === this || [...this.descendants()].includes(other);
  }

  /** Taken away by the swap, as htmx's outerHTML takes the old form: it, and all it held, off the page. */
  detach() {
    this.isConnected = false;
    for (const node of this.descendants()) node.isConnected = false;
    return this;
  }
}

/** The form shape the guide documents, its text field refused or not. */
const form = (refused) => {
  const field = new Node('textarea', { 'aria-invalid': refused ? 'true' : 'false' });
  return { form: new Node('form', {}, [new Node('input', { type: 'hidden' }), field, new Node('button')]), field };
};

describe('whereFocusGoes', () => {
  it('focuses the first invalid field of the new form a 422 swapped in, never one of the old form it replaced', () => {
    // A second refusal: the old form's field was marked too, and focusing it would leave focus on the body.
    const old = form(true);
    old.form.detach();
    const answered = form(true);

    assert.equal(focus.whereFocusGoes(answered.form, null, new WeakSet()), answered.field);
    // The old form, which a swap's target still is, is off the page: nothing in it can take focus.
    assert.equal(focus.whereFocusGoes(old.form, null, new WeakSet()), null);
  });

  it('leaves focus where it is when it is already on a refused field of what settled', () => {
    const answered = form(true);

    assert.equal(focus.whereFocusGoes(answered.form, answered.field, new WeakSet()), null);
  });

  it('leaves focus on a refused field though the form it answered brought a heading of its own', () => {
    const field = new Node('textarea', { 'aria-invalid': 'true' });
    const heading = new Node('h2', { 'data-focus': '' });
    const answered = new Node('form', {}, [heading, field, new Node('button')]);

    assert.equal(focus.whereFocusGoes(answered, field, new WeakSet()), null);
  });

  it('takes focus from the submit button htmx gave it back to, by its id, to the refused field', () => {
    const answered = form(true);
    const button = answered.form.children[2];
    button.attributes.id = 'new-note-submit';

    assert.equal(focus.whereFocusGoes(answered.form, button, new WeakSet()), answered.field);
  });

  it('takes focus from a field that was not refused, submitted from with Enter, to the one that was', () => {
    const title = new Node('input', { 'aria-invalid': 'false' });
    const text = new Node('textarea', { 'aria-invalid': 'true' });
    const answered = new Node('form', {}, [title, text, new Node('button')]);

    assert.equal(focus.whereFocusGoes(answered, title, new WeakSet()), text);
  });

  it('otherwise focuses the first [data-focus] the swap brought, once', () => {
    const heading = new Node('h2', { 'data-focus': '' });
    const step = new Node('section', {}, [heading]);
    const seen = new WeakSet();

    assert.equal(focus.whereFocusGoes(step, null, seen), heading);
    assert.equal(focus.whereFocusGoes(step, null, seen), null);
  });

  it('reads the settled element itself, as a morph or a swap that brought it settles it', () => {
    const heading = new Node('h2', { 'data-focus': '' });

    assert.equal(focus.whereFocusGoes(heading, null, new WeakSet()), heading);
  });

  it('moves nothing when a form is answered without a refusal', () => {
    assert.equal(focus.whereFocusGoes(form(false).form, null, new WeakSet()), null);
  });
});
