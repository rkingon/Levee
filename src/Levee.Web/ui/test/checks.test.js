import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, it } from 'node:test';
import { checkBudget, checkCssImport, checkModule, className, format, rules, tagsIn } from '../checks.js';

const element = (tag, body) => checkModule(body, `src/elements/${tag}.ts`, { element: tag });
const module = (body, what = {}) => checkModule(body, 'src/lib/money.ts', what);
const ids = (problems) => problems.map((p) => rules[p.rule].id);

const good = `
import { LeveeElement } from 'levee';
const money = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' });
export const cents = (text: string): number => Math.round(Number(text) * 100);
export default class XMoney extends LeveeElement {
  static observedAttributes = ['data-value'];
  #seen = 0;
  protected connected(signal: AbortSignal): void {
    this.on(document, 'keydown', () => this.#seen++);
    window.addEventListener('resize', () => undefined, { signal });
    this.querySelector('output')!.textContent = money.format(this.#seen);
  }
}
declare global {
  interface HTMLElementTagNameMap {
    'x-money': XMoney;
  }
}
`;

describe('a module that only declares', () => {
  it('passes', () => assert.deepEqual(element('x-money', good), []));

  it('may import levee for its effects only as the entry', () => {
    assert.deepEqual(checkModule(`import 'levee';`, 'src/main.ts', { entry: true }), []);
    assert.deepEqual(ids(module(`import 'htmx-ext-response-targets';`)), ['LEVEE028']);
  });
});

describe('LEVEE028: a top-level side effect', () => {
  for (const [what, body] of [
    ['a call', `document.body.classList.add('ready');`],
    ['a listener', `document.addEventListener('click', () => {}, { signal: AbortSignal.abort() });`],
    ['a let', `let open = false;`],
    ['a DOM read', `const body = document.body;`],
    ['a call in a const', `const width = measure();`],
    ['a static block', `export default class XA extends LeveeElement { static { go(); } }`],
  ]) {
    it(`fires on ${what}`, () => assert.ok(ids(module(body)).includes('LEVEE028'), what));
  }

  it("doesn't fire on pure constants, helpers, types and classes", () => {
    assert.deepEqual(
      module(`
        import type { Problem } from 'levee';
        export type Kind = 'a' | 'b';
        export interface Shape { readonly kind: Kind }
        export enum Mode { On, Off }
        const pattern = /^\\d+$/;
        const known = new Set(['a', 'b']);
        export const LIMIT = 10 * 2;
        export const dev = import.meta.env.DEV;
        export function clamp(n: number): number { return Math.min(n, LIMIT); }
        export class Helper { static readonly names = Object.freeze(['x']); }
      `),
      [],
    );
  });
});

describe('LEVEE029: customElements.define by hand', () => {
  it('fires', () => assert.deepEqual(ids(module(`export function define() { customElements.define('x-a', class extends HTMLElement {}); }`)), ['LEVEE029']));
  it("doesn't fire on get", () => assert.deepEqual(module(`export const has = () => customElements.get('x-a') !== undefined;`), []));
});

describe('LEVEE030: an element file', () => {
  it('fires on a name that is no tag', () => assert.deepEqual(ids(element('money', good)), ['LEVEE030']));
  it('fires on no default class', () => assert.deepEqual(ids(element('x-money', `export const a = 1;`)), ['LEVEE030']));
  it('fires on a class extending HTMLElement', () =>
    assert.ok(element('x-money', `export default class XMoney extends HTMLElement {}`).some((p) => p.args[1].includes('not LeveeElement'))));
  it('fires on a class named for another tag', () =>
    assert.ok(element('x-money', `import { LeveeElement } from 'levee';\nexport default class Money extends LeveeElement { protected connected(): void {} }`)
      .some((p) => p.args[1].includes('not XMoney'))));
  it('fires on an overridden connectedCallback', () =>
    assert.ok(element('x-money', `import { LeveeElement } from 'levee';\nexport default class XMoney extends LeveeElement { override connectedCallback(): void {} protected connected(): void {} }`)
      .some((p) => p.args[1].includes('overrides connectedCallback'))));
  it('fires on another tag in HTMLElementTagNameMap', () =>
    assert.ok(element('x-money', good.replace(`'x-money': XMoney`, `'x-cash': XMoney`)).some((p) => p.args[1].includes('<x-cash>'))));
  it('names the class for the tag', () => assert.equal(className('x-money-input'), 'XMoneyInput'));
});

describe('LEVEE031: an element that renders', () => {
  for (const body of [
    `this.innerHTML = '<b>a</b>';`,
    `this.outerHTML = '';`,
    `this.insertAdjacentHTML('beforeend', '<b>a</b>');`,
    `this.attachShadow({ mode: 'open' });`,
    `document.write('a');`,
    `new DOMParser();`,
  ]) {
    it(`fires on ${body}`, () => assert.deepEqual(ids(module(`export function f(this: HTMLElement) { ${body} }`)), ['LEVEE031']));
  }
  it("doesn't fire on textContent or a cloned template", () =>
    assert.deepEqual(module(`export function f(t: HTMLTemplateElement, e: HTMLElement) { e.textContent = 'a'; e.append(t.content.cloneNode(true)); }`), []));

  for (const body of [
    `const li = document.createElement('li'); this.append(li);`,
    `this.appendChild(document.createElement('b'));`,
    `const d = this.ownerDocument; d.createElement('p');`,
    `const doc = document; this.replaceChildren(doc.createElement('li'));`,
    `this.insertBefore(document.createElementNS('http://www.w3.org/2000/svg', 'svg'), null);`,
  ]) {
    it(`fires once on DOM it builds: ${body}`, () => assert.deepEqual(ids(module(`export function f(this: HTMLElement) { ${body} }`)), ['LEVEE031']));
  }
  it("doesn't fire on moving what the server rendered, or on text", () =>
    assert.deepEqual(module(`export function f(list: HTMLElement, item: HTMLElement) { list.append(item); list.insertBefore(item, null); list.replaceChildren(...[item]); item.append('a'); }`), []));
});

describe('LEVEE032: an element that fetches', () => {
  for (const body of [`fetch('/a');`, `window.fetch('/a');`, `new XMLHttpRequest();`, `new EventSource('/a');`, `new WebSocket('ws://a');`, `navigator.sendBeacon('/a');`]) {
    it(`fires on ${body}`, () => assert.deepEqual(ids(module(`export function f() { ${body} }`)), ['LEVEE032']));
  }
  it("doesn't fire on htmx", () => assert.deepEqual(module(`import { htmx } from 'levee';\nexport function f(e: Element) { htmx.trigger(e, 'search'); }`), []));

  for (const body of [
    `const f = globalThis.fetch; f('/a');`,
    `const f = window.fetch; return f;`,
    `const { fetch: get } = window; get('/a');`,
    `const g = globalThis; g.fetch('/a');`,
    `const f = fetch; const again = f; again('/a');`,
    `run(window.fetch);`,
    `return window.fetch.bind(window);`,
  ]) {
    it(`fires on fetch by another name: ${body}`, () => assert.deepEqual(ids(module(`export function f(run: (f: unknown) => void) { ${body} }`)), ['LEVEE032']));
  }
  it("doesn't fire on a name that's only called fetch", () =>
    assert.deepEqual(
      module(`export type Get = typeof fetch;
        export const options = { fetch: 'lazy' };
        export class Loader { fetch(): string { return 'a'; } }
        export function f(this: HTMLElement, loader: Loader) { return [this.dataset.fetch, loader.fetch()]; }`),
      [],
    ));
});

describe('LEVEE033: a global listener without the signal', () => {
  for (const body of [
    `document.addEventListener('click', h);`,
    `window.addEventListener('resize', h, true);`,
    `document.body.addEventListener('click', h, { capture: true });`,
  ]) {
    it(`fires on ${body}`, () => assert.deepEqual(ids(module(`export function f(h: () => void) { ${body} }`)), ['LEVEE033']));
  }
  for (const body of [
    `const d = document; d.addEventListener('click', h);`,
    `const w = window; const again = w; again.addEventListener('resize', h);`,
    `const { body } = document; body.addEventListener('click', h);`,
    `this.ownerDocument.addEventListener('click', h);`,
  ]) {
    it(`fires on a global by another name: ${body}`, () => assert.deepEqual(ids(module(`export function f(this: HTMLElement, h: () => void) { ${body} }`)), ['LEVEE033']));
  }
  it("doesn't fire on a global by another name with the signal", () =>
    assert.deepEqual(module(`export function f(h: () => void, signal: AbortSignal) { const d = document; d.addEventListener('click', h, { signal }); }`), []));

  it("doesn't fire with the signal, or on the element itself", () =>
    assert.deepEqual(
      module(`export function f(this: HTMLElement, h: () => void, signal: AbortSignal, options: AddEventListenerOptions) {
        document.addEventListener('click', h, { signal });
        window.addEventListener('resize', h, options);
        this.addEventListener('click', h);
      }`),
      [],
    ));
});

describe('LEVEE026: a stylesheet imported from a script', () => {
  it('fires', () => assert.equal(rules[checkCssImport('./money.css', 'src/elements/x-money.ts').rule].id, 'LEVEE026'));
  it("doesn't fire on a script or a CSS URL", () => {
    assert.equal(checkCssImport('./money.ts', 'src/elements/x-money.ts'), null);
    assert.equal(checkCssImport('./money.css?url', 'src/elements/x-money.ts'), null);
  });
});

describe('LEVEE034: a page over its budget', () => {
  const chunks = [
    { fileName: 'assets/main.js', size: 30 * 1024, imports: ['assets/shared.js'], tag: null, entry: true },
    { fileName: 'assets/shared.js', size: 2 * 1024, imports: [], tag: null, entry: false },
    { fileName: 'assets/x-chart.js', size: 12 * 1024, imports: ['assets/shared.js'], tag: 'x-chart', entry: false },
    { fileName: 'assets/x-money.js', size: 1024, imports: [], tag: 'x-money', entry: false },
  ];
  it('fires for the page whose tags load too much', () => {
    const found = checkBudget(chunks, [{ file: 'Pages/Chart.razor', tags: ['x-chart'] }, { file: 'Pages/Money.razor', tags: ['x-money'] }], 40);
    assert.deepEqual(found.map((p) => [rules[p.rule].id, p.file, p.args[1]]), [['LEVEE034', 'Pages/Chart.razor', '44.0']]);
  });
  it("doesn't fire within it", () => assert.deepEqual(checkBudget(chunks, [{ file: 'Pages/Money.razor', tags: ['x-money'] }], 40), []));
});

describe('messages', () => {
  it('are the descriptors, as MSBuild reads an error', () => {
    const [problem] = module(`let open = false;`);
    assert.match(format(problem), /^src\/lib\/money\.ts\(1,1\): error LEVEE028: src\/lib\/money\.ts runs let open = false; .*Fix: .*\(dotnet levee explain LEVEE028\)$/);
  });

  it('unescape doubled braces', () => assert.match(format({ rule: 'WebGlobalListener', file: 'f', line: 1, column: 1, args: ['f', 'document'] }), /\{ signal \}/));

  it('name every rule the checks raise', () => {
    const source = readFileSync(join(dirname(fileURLToPath(import.meta.url)), '..', 'checks.js'), 'utf8');
    for (const [, name] of source.matchAll(/(?:rule: |raise\()'(Web[A-Z]\w+)'/g)) assert.ok(rules[name], `rules.json has no ${name}`);
  });

  it('find tags in markup', () => assert.deepEqual(tagsIn('<x-money>\n<levee-toasts data-a>\n<div><x-a-b/>'), ['x-money', 'levee-toasts', 'x-a-b']));
});
