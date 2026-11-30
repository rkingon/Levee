import htmx from 'htmx.org';
import { Idiomorph } from 'idiomorph';
import { owned } from './owned.ts';
import { morphing, removing, watchSwaps } from './watch.ts';

/*
 * A morph leaves what the client owns (owned.ts), and what the reader is typing into the control they're in, and brings
 * everything else to what the server rendered: one policy for every element, so none fights the morph with an observer of
 * its own.
 */

/** An input whose value is its label or a constant, never what the reader types: morphed focused or not. */
const fixedValue = new Set(['button', 'submit', 'reset', 'image', 'checkbox', 'radio', 'hidden']);

/**
 * The control the reader is editing: focused, and one whose value they type or pick. Only its value is kept; a focused
 * button or link is morphed as any element, its text and URL the server's.
 */
const editing = (node: Node): node is HTMLElement => {
  if (!(node instanceof HTMLElement) || node !== node.ownerDocument.activeElement) return false;
  if (node instanceof HTMLInputElement) return !fixedValue.has(node.type);
  return node instanceof HTMLTextAreaElement || node instanceof HTMLSelectElement || node.isContentEditable;
};

/** What a select being edited had picked, put back once its options are morphed. */
const picked = new WeakMap<HTMLSelectElement, string[]>();

/** The server's attributes on `to`, but for those it owns. */
function syncAttributes(to: Element, from: Element): void {
  const mine = owned(to);
  for (const attribute of from.attributes) {
    if (!mine.has(attribute.name) && to.getAttribute(attribute.name) !== attribute.value) to.setAttribute(attribute.name, attribute.value);
  }
  for (const attribute of [...to.attributes]) {
    if (!mine.has(attribute.name) && !from.hasAttribute(attribute.name)) to.removeAttribute(attribute.name);
  }
}

const callbacks = {
  beforeAttributeUpdated: (name: string, element: Element): boolean => !owned(element).has(name) && !(name === 'value' && editing(element)),
  beforeNodeMorphed: (old: Node, next: Node): boolean => {
    if (import.meta.env.DEV) morphing(old, next);
    if (!(old instanceof Element)) return true;
    if (old instanceof HTMLSelectElement && editing(old)) picked.set(old, [...old.selectedOptions].map((option) => option.value));
    // A textarea's text, or an editable element's, is what's being typed: its attributes are the server's, its content the reader's.
    const keepsChildren = owned(old).has('children') || (editing(old) && !(old instanceof HTMLInputElement) && !(old instanceof HTMLSelectElement));
    if (!keepsChildren) return true;
    if (next instanceof Element) syncAttributes(old, next);
    return false;
  },
  afterNodeMorphed: (old: Node): void => {
    if (!(old instanceof HTMLSelectElement)) return;
    const values = picked.get(old);
    picked.delete(old);
    if (values === undefined || !values.some((value) => [...old.options].some((option) => option.value === value))) return;
    for (const option of old.options) option.selected = values.includes(option.value);
  },
  beforeNodeRemoved: (node: Node): boolean => {
    if (import.meta.env.DEV) removing(node);
    return true;
  },
};

/** Said where it can't be missed in development; in production, said in the console. */
export function loud(message: string): void {
  console.error(message);
  if (import.meta.env.DEV) document.dispatchEvent(new CustomEvent('levee:problem', { detail: { message } }));
}

const styles: Record<string, 'outerHTML' | 'innerHTML'> = { morph: 'outerHTML', 'morph:outerHTML': 'outerHTML', 'morph:innerHTML': 'innerHTML' };

/** `hx-ext="morph"` where a morph is used, never the body's: Levee's own, so a morph's config is never code (idiomorph's evaluates it). */
export function defineMorph(): void {
  htmx.defineExtension('morph', {
    isInlineSwap: (swapStyle) => styles[swapStyle] === 'outerHTML',
    handleSwap: (swapStyle, target, fragment) => {
      if (!swapStyle.startsWith('morph')) return false;
      const morphStyle = styles[swapStyle];
      if (morphStyle === undefined) {
        loud(`hx-swap="${swapStyle}" isn't a morph: it's morph (or morph:outerHTML), or morph:innerHTML.`);
        return false;
      }
      return Idiomorph.morph(target, (fragment as DocumentFragment).children, { morphStyle, callbacks }) as Node[];
    },
  });
}

/** Whether a morph swap may run here: the extension named on the element or an ancestor (`hx-ext` is always inherited). */
const morphHere = (element: Element): boolean => {
  for (let at: Element | null = element; at !== null; at = at.parentElement) {
    const named = (at.getAttribute('hx-ext') ?? '').split(',').map((name) => name.trim());
    if (named.includes('ignore:morph')) return false;
    if (named.includes('morph')) return true;
  }
  return false;
};

/**
 * A morph with no extension in scope would swap as plain HTML without a word, wiping what the client owns: said as htmx
 * reads the element, and, in development, its swap refused.
 */
export function holdMorphs(): void {
  if (import.meta.env.DEV) watchSwaps();
  document.addEventListener('htmx:afterProcessNode', (event) => {
    const element = (event as CustomEvent<{ elt: Element }>).detail.elt;
    const swap = element.getAttribute('hx-swap') ?? '';
    if (swap.startsWith('morph') && !morphHere(element)) loud(`<${element.localName}> swaps by ${swap}, but no hx-ext="morph" is on it or around it: add hx-ext="morph" where the morph is used.`);
  });
  document.addEventListener('htmx:beforeSwap', (event) => {
    const detail = (event as CustomEvent<{ elt: Element; shouldSwap: boolean; xhr: XMLHttpRequest }>).detail;
    const swap = detail.xhr.getResponseHeader('HX-Reswap') ?? detail.elt.getAttribute('hx-swap') ?? '';
    if (!swap.startsWith('morph') || morphHere(detail.elt)) return;
    loud(`A response to <${detail.elt.localName}> swaps by ${swap}, but no hx-ext="morph" is on it or around it: add hx-ext="morph" where the morph is used.`);
    if (import.meta.env.DEV) detail.shouldSwap = false;
  });
}
