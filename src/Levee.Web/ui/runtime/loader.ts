/// <reference path="./virtual.d.ts" />
import shared from 'virtual:levee/shared-elements';
import { LeveeElement } from './element.ts';

type Load = () => Promise<CustomElementConstructor>;

/** A file's name is its tag: `src/elements/x-money.ts` is `<x-money>`. */
const tagOf = (path: string): string => path.replace(/^.*\/|\.ts$/g, '');

/**
 * The only place an element is defined. A tag's module loads the first time the page shows it undefined, however it arrived
 * (the first paint, a swap, a cloned template, a history restore), watched by one observer of the document. A tag with a
 * prefix the web's elements use but no file of its own is a typo, said in the console.
 */
export function startLoader(): void {
  const loaders = new Map<string, Load>();
  // Levee's own layout elements, then the web's, then its shared projects': a tag is the first one's.
  for (const [path, load] of Object.entries(import.meta.glob<CustomElementConstructor>('./elements/*.ts', { import: 'default' }))) loaders.set(tagOf(path), load);
  for (const [path, load] of Object.entries(import.meta.glob<CustomElementConstructor>('/src/elements/*.ts', { import: 'default' }))) {
    if (!loaders.has(tagOf(path))) loaders.set(tagOf(path), load);
  }
  for (const [tag, load] of Object.entries(shared)) if (!loaders.has(tag)) loaders.set(tag, load);
  const prefixes = new Set([...loaders.keys()].map((tag) => tag.split('-')[0]));
  const requested = new Set<string>();

  const load = (root: Element | Document): void => {
    const waiting = [...root.querySelectorAll(':not(:defined)')];
    if (root instanceof Element && !root.matches(':defined')) waiting.push(root);
    for (const { localName: tag } of waiting) {
      if (requested.has(tag) || !prefixes.has(tag.split('-')[0] ?? '')) continue;
      requested.add(tag);
      const module = loaders.get(tag);
      if (module === undefined) {
        console.error(`<${tag}> has no element: add ui/src/elements/${tag}.ts, or fix the tag's spelling.`);
        continue;
      }
      module().then(
        (element) => {
          if (!(element.prototype instanceof LeveeElement)) {
            console.error(`<${tag}>'s module doesn't default-export a class extending LeveeElement, so it isn't defined.`);
            return;
          }
          if (customElements.get(tag) === undefined) customElements.define(tag, element);
        },
        (error: unknown) => {
          requested.delete(tag);
          console.error(`<${tag}> failed to load.`, error);
        },
      );
    }
  };

  new MutationObserver((records) => {
    for (const record of records) for (const node of record.addedNodes) if (node instanceof Element) load(node);
  }).observe(document.documentElement, { childList: true, subtree: true });
  load(document);
}
