import htmx from 'htmx.org';
import { Idiomorph } from 'idiomorph';

/**
 * What a morph leaves alone: the attributes an element names in `data-client-owned` (`hidden aria-expanded`), and its
 * children when it names `children`. The server renders the rest, so a morph brings everything else to what it rendered.
 * One policy for every element, so none fights the morph with an observer of its own.
 */
const OWNED = 'data-client-owned';

const owned = (element: Element): Set<string> => new Set((element.getAttribute(OWNED) ?? '').split(/\s+/).filter((name) => name.length > 0));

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
  beforeAttributeUpdated: (name: string, element: Element): boolean => !owned(element).has(name),
  beforeNodeMorphed: (old: Node, next: Node): boolean => {
    if (!(old instanceof Element) || !owned(old).has('children')) return true;
    if (next instanceof Element) syncAttributes(old, next);
    return false;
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
      return Idiomorph.morph(target, (fragment as DocumentFragment).children, { morphStyle, ignoreActiveValue: true, callbacks }) as Node[];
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
