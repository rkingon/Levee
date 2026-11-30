import { OWNED, owned } from './owned.ts';

/**
 * Development only: what a script changed inside an element (a library's canvas size, nodes it added, text it wrote), so a
 * morph about to put back what the server rendered there says so, once per element. A swap's own changes aren't a script's:
 * they're dropped as htmx says the swap is done, before an observer hears of them.
 */

const watching: MutationObserverInit = { subtree: true, childList: true, attributes: true, characterData: true, attributeOldValue: true };

let observer: MutationObserver | null = null;
let held: MutationRecord[] = [];
const roots = new WeakSet<Node>();
const added = new WeakSet<Node>();
const written = new WeakSet<Node>();
const attributes = new WeakMap<Element, Set<string>>();
const warned = new WeakSet<Element>();

/** The element a node is inside, nearest first. */
const rootOf = (node: Node | null): Element | null => {
  for (let at = node; at !== null; at = at.parentNode) if (roots.has(at) && at instanceof Element) return at;
  return null;
};

/** A class list without the classes htmx adds and removes around a request. */
const classes = (value: string | null): string =>
  (value ?? '')
    .split(/\s+/)
    .filter((name) => name.length > 0 && !name.startsWith('htmx-'))
    .sort()
    .join(' ');

/** Whether two values of an attribute look the same: a class list but htmx's, and an empty style as none (a library that reset one). */
const same = (name: string, a: string | null, b: string | null): boolean =>
  name === 'class' ? classes(a) === classes(b) : name === 'style' ? (a ?? '').trim() === (b ?? '').trim() : a === b;

function note(records: readonly MutationRecord[]): void {
  for (const record of records) {
    if (rootOf(record.target) === null) continue;
    if (record.type === 'childList') {
      for (const node of record.addedNodes) added.add(node);
    } else if (record.type === 'characterData') {
      written.add(record.target);
    } else if (record.target instanceof Element && record.attributeName !== null && record.attributeName !== OWNED) {
      if (same(record.attributeName, record.oldValue, record.target.getAttribute(record.attributeName))) continue;
      const names = attributes.get(record.target) ?? new Set<string>();
      names.add(record.attributeName);
      attributes.set(record.target, names);
    }
  }
}

const watcher = (): MutationObserver => {
  observer ??= new MutationObserver((records) => note([...held.splice(0), ...records]));
  return observer;
};

/** `connect`, with what it changes in `element`, and whatever a library it starts changes later, noted as a script's. */
export function watched(element: Element, connect: () => void): void {
  const observing = watcher();
  // What changed before the element connected is whoever's it was: a swap's, dropped as it ends, or else a script's.
  held.push(...observing.takeRecords());
  queueMicrotask(() => note(held.splice(0)));
  roots.add(element);
  observing.observe(element, watching);
  connect();
  note(observing.takeRecords());
}

/** What a swap changed is the server's; htmx says the swap is done before an observer hears of it. */
export function watchSwaps(): void {
  document.addEventListener('htmx:afterSwap', () => {
    held = [];
    observer?.takeRecords();
  });
}

function warn(element: Element, what: string): void {
  warned.add(element);
  console.warn(
    `<${element.localName}> was changed by script (${what}), and a morph is putting back what the server rendered there. Fix: declare what the element owns, static override readonly owns = 'children' in its class (or data-client-owned on its tag: children, or the attributes it sets), so a morph leaves it; or render that state on the server.`,
  );
}

/** Said when a morph is about to bring `old` to `next` over something a script changed. */
export function morphing(old: Node, next: Node): void {
  const element = rootOf(old);
  if (element === null || warned.has(element)) return;
  if (old instanceof Element && next instanceof Element) {
    const mine = owned(old);
    for (const name of attributes.get(old) ?? []) {
      if (!mine.has(name) && !same(name, old.getAttribute(name), next.getAttribute(name))) return warn(element, old === element ? `its ${name}` : `the ${name} of a <${old.localName}> in it`);
    }
  } else if (old.nodeType === Node.TEXT_NODE && (written.has(old) || added.has(old)) && old.nodeValue !== next.nodeValue) {
    warn(element, `text it wrote${old.parentElement === null ? '' : ` in a <${old.parentElement.localName}>`}`);
  }
}

/** Said when a morph is about to remove a node a script added. */
export function removing(node: Node): void {
  if (!added.has(node)) return;
  const element = rootOf(node.parentNode);
  if (element !== null && !warned.has(element)) warn(element, node instanceof Element ? `a <${node.localName}> it added` : 'text it added');
}
