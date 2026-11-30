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
 * inside it, else the first `[data-focus]` not `seen` before (a new step's heading). Null when it stays where it is.
 */
export function whereFocusGoes<T extends Focusable>(settled: T, active: unknown, seen: WeakSet<object>): T | null {
  if (!settled.isConnected) return null;
  const [invalid] = within(settled, '[aria-invalid="true"]');
  if (invalid !== undefined && !settled.contains(active)) return invalid;
  for (const element of within(settled, '[data-focus]')) {
    if (seen.has(element)) continue;
    seen.add(element);
    return element;
  }
  return null;
}
