/** What `whereFocusGoes` reads of an element: enough of the DOM's to be tested without a browser. */
export interface Focusable {
  readonly isConnected: boolean;
  matches(selectors: string): boolean;
  querySelectorAll(selectors: string): Iterable<Focusable>;
  contains(other: unknown): boolean;
}

const within = <T extends Focusable>(root: T, selector: string): T[] => [...(root.matches(selector) ? [root] : []), ...(root.querySelectorAll(selector) as Iterable<T>)];

/**
 * Where focus goes once a swap has settled `settled`, the element htmx settled (the new form, for a form that replaced
 * itself; never the old one it took away): a refusal's first field marked `aria-invalid="true"`, unless focus is already
 * on one of its refused fields (htmx gives focus back to the element of the same id, the submit button an id names
 * included, which mustn't keep it); with no refusal, the first `[data-focus]` not `seen` before (a new step's heading).
 * Null when it stays where it is.
 */
export function whereFocusGoes<T extends Focusable>(settled: T, active: unknown, seen: WeakSet<object>): T | null {
  if (!settled.isConnected) return null;
  const refused = within(settled, '[aria-invalid="true"]');
  const [invalid] = refused;
  if (invalid !== undefined) return refused.includes(active as T) ? null : invalid;
  for (const element of within(settled, '[data-focus]')) {
    if (seen.has(element)) continue;
    seen.add(element);
    return element;
  }
  return null;
}
