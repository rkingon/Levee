/**
 * What the client owns, which a morph leaves as the browser has it: the attributes an element names in `data-client-owned`
 * (`hidden aria-expanded`), and its children when it names `children`. An element's class says the same with `static owns`,
 * which it writes into the attribute as it connects, so what a library builds in it is declared once, with its code. A
 * modal dialog's `open` is the browser's; a nonmodal one's is the server's, as any attribute.
 */
export const OWNED = 'data-client-owned';

const names = (value: unknown): string[] => (typeof value === 'string' ? value.split(/\s+/).filter((name) => name.length > 0) : []);

/** The class's `static owns`, when the element is one of Levee's. */
const declared = (element: Element): string[] => names((element.constructor as { owns?: unknown }).owns);

export function owned(element: Element): Set<string> {
  const mine = new Set([...names(element.getAttribute(OWNED)), ...declared(element)]);
  // The server doesn't render what the class declares, so a morph must keep the attribute that says it.
  if (declared(element).length > 0) mine.add(OWNED);
  // Set by showModal, close, Escape and a command; taken away by a morph, a modal dialog vanishes still modal, the page inert.
  if (element.localName === 'dialog' && element.matches(':modal')) mine.add('open');
  return mine;
}

/** The class's `static owns`, added to what the server named on the tag. */
export function declareOwned(element: Element): void {
  const own = declared(element);
  if (own.length === 0) return;
  const named = names(element.getAttribute(OWNED));
  const value = [...new Set([...named, ...own])].join(' ');
  if (element.getAttribute(OWNED) !== value) element.setAttribute(OWNED, value);
}
