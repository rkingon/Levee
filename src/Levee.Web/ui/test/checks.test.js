import assert from 'node:assert/strict';
import { cpSync, mkdirSync, mkdtempSync, readFileSync, rmSync, symlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, describe, it } from 'node:test';
import { checkBudget, checkCssImport, checkModule, className, format, pageTags, rules, tagsIn } from '../checks.js';
import { checkTypes } from '../types.js';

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
`;

const declared = `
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
  it('fires on its own HTMLElementTagNameMap, which the build declares', () => {
    const problems = element('x-money', good + declared);
    assert.deepEqual(problems.map((p) => [p.rule, p.line]), [['WebElementTypes', 16]]);
    assert.deepEqual(ids(problems), ['LEVEE030']);
  });
  it('fires on it exported from the global block', () =>
    assert.deepEqual(ids(element('x-money', good + declared.replace('  interface', '  export interface'))), ['LEVEE030']));
  it("doesn't fire on another module's global declarations, or an element's other ones", () => {
    assert.deepEqual(module(declared.replace('XMoney', 'HTMLElement')), []);
    assert.deepEqual(element('x-money', `${good}declare global {\n  interface Window {\n    money: number;\n  }\n}\n`), []);
  });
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
  const razor = (files) => Object.entries(files).map(([file, text]) => ({ file, text }));
  const over = (pages) => checkBudget(chunks, pages, 40).map((p) => [rules[p.rule].id, p.file, p.args[1], p.args[3]]);
  const layout = { 'Components/App.razor': '<html><body><SiteHeader /><Routes /></body></html>', 'Components/SiteHeader.razor': '<header><x-money></x-money></header>' };

  it('fires for the page whose tags load too much', () => {
    assert.deepEqual(over([{ file: 'Pages/Chart.razor', tags: [{ tag: 'x-chart', via: [] }] }, { file: 'Pages/Money.razor', tags: [{ tag: 'x-money', via: [] }] }]), [
      ['LEVEE034', 'Pages/Chart.razor', '44.0', 'the entry 32.0 KB, <x-chart> 12.0 KB (its own markup)'],
    ]);
  });

  it("fires for a page whose region's fragment carries the heavy element, naming the fragment", () => {
    const pages = pageTags(razor({
      ...layout,
      'Pages/Activity.razor': '@page "/{team}/activity"\n<HxRegion Get="@NoteActivity.For(Team)"><p>Counting...</p></HxRegion>',
      'NoteActivity.razor': '@attribute [Fragment("/{team}/notes/activity")]\n@* <x-other> in a comment is no tag *@\n<x-chart data-points="@Points"><canvas></canvas></x-chart>',
    }));
    assert.deepEqual(over(pages), [
      ['LEVEE034', 'Pages/Activity.razor', '45.0', 'the entry 32.0 KB, <x-chart> 12.0 KB (fragment NoteActivity), <x-money> 1.0 KB (layout App > component SiteHeader)'],
    ]);
  });

  it('fires through a component and the fragment its region loads, and a form posting to one', () => {
    const pages = pageTags(razor({
      'Pages/Dashboard.razor': '@page "/dashboard"\n<Panel Team="@Team" />',
      'Panel.razor': '<section><HxRegion Get="@Sales.For(Team)" /></section>',
      'Sales.razor': '@attribute [Fragment("/{team}/sales")]\n<Levee.Web.HxRegion Get="@SalesChart.For(Team)" />',
      'SalesChart.razor': '@attribute [Fragment("/{team}/sales/chart")]\n<x-chart></x-chart>',
      'Pages/Order.razor': '@page "/order"\n<HxForm Post="@SaveOrder.For(Team)"></HxForm>',
      'SaveOrder.razor': '@attribute [Fragment("/{team}/order", Method = FragmentMethod.Post)]\n<x-chart></x-chart>',
    }));
    assert.deepEqual(over(pages), [
      ['LEVEE034', 'Pages/Dashboard.razor', '44.0', 'the entry 32.0 KB, <x-chart> 12.0 KB (component Panel > fragment Sales > fragment SalesChart)'],
      ['LEVEE034', 'Pages/Order.razor', '44.0', 'the entry 32.0 KB, <x-chart> 12.0 KB (fragment SaveOrder)'],
    ]);
  });

  it("follows a fragment's URL its code-behind makes, and a shared project's component", () => {
    const pages = pageTags(
      razor({ 'Pages/Home.razor': '@page "/"\n<HxRegion Get="@Url" />\n@code { FragmentUrl Url => Trend.For(); }', 'Trend.razor': '<Shared.Spark />' }),
      razor({ '../App.Web/Spark.razor': '<x-chart></x-chart>' }),
    );
    assert.deepEqual(pages, [{ file: 'Pages/Home.razor', tags: [{ tag: 'x-chart', via: [{ name: 'Trend', kind: 'fragment' }, { name: 'Spark', kind: 'component' }] }] }]);
  });

  it("fires for what a live page's stream sends its region and its feed, as the web's C# says", () => {
    const pages = pageTags(
      razor({
        'Pages/Board.razor': '@page "/board"\n<HxLive Stream="/board/live">\n<HxRegion Get="@Tally.For()" Push="@BoardEvents.Changed" />\n</HxLive>',
        'Pages/Replies.razor': '@page "/replies"\n<HxLive Stream="/replies/live"><HxFeed Html="@ReplyEvents.Written"></HxFeed></HxLive>',
        'Pages/Quiet.razor': '@page "/quiet"\n<HxLive Stream="/quiet/live"><HxFeed Html="@QuietEvents.Said"></HxFeed></HxLive>',
        'Tally.razor': '@attribute [Fragment("/board/tally")]\n<p>@Count</p>',
        'BoardChart.razor': '@attribute [Fragment("/board/chart")]\n<x-chart></x-chart>',
        'Reply.razor': '<x-chart></x-chart>',
      }),
      [],
      razor({
        'BoardEndpoints.cs': 'app.MapGet("/board/live", (LeveeClient c) => c.Live(new WatchBoard(), LiveEvent.Push(BoardEvents.Changed, BoardChart.For())));',
        'ReplyEndpoints.cs': 'c.Live(new WatchReplies(), async (item, _) => LiveEvent.Html(global::Web.ReplyEvents.Written, await fragments.RenderAsync<Reply>(new { Item = item })));',
      }),
    );
    assert.deepEqual(over(pages), [
      ['LEVEE034', 'Pages/Board.razor', '44.0', 'the entry 32.0 KB, <x-chart> 12.0 KB (fragment BoardChart)'],
      ['LEVEE034', 'Pages/Replies.razor', '44.0', 'the entry 32.0 KB, <x-chart> 12.0 KB (component Reply)'],
    ]);
  });

  it('terminates on a cycle of fragments and components', () => {
    const pages = pageTags(razor({
      'Pages/Loop.razor': '@page "/loop"\n<HxRegion Get="@Ping.For()" />',
      'Ping.razor': '<HxButton Post="@Pong.For()">Pong</HxButton><x-money></x-money>',
      'Pong.razor': '<Ping /><HxRegion Get="@Ping.For()" /><Pages.Loop />',
    }));
    assert.deepEqual(pages, [{ file: 'Pages/Loop.razor', tags: [{ tag: 'x-money', via: [{ name: 'Ping', kind: 'fragment' }] }] }]);
  });

  it("doesn't fire within it, nor for a page that loads no heavy element", () => {
    const pages = pageTags(razor({
      ...layout,
      'Pages/Notes.razor': '@page "/notes"\n<HxRegion Get="@NoteList.For(Team)"><NoteList /></HxRegion>\n@code { IReadOnlyList<SalesChart> charts = []; }',
      'NoteList.razor': '@attribute [Fragment("/notes/list")]\n<ul><li><x-money></x-money></li></ul>',
      'SalesChart.razor': '<x-chart></x-chart>',
    }));
    assert.deepEqual(over(pages), []);
    assert.deepEqual(checkBudget(chunks, [{ file: 'Pages/Money.razor', tags: [{ tag: 'x-money', via: [] }] }], 40), []);
  });

  it('names the three heaviest and counts the rest', () => {
    const many = ['x-a', 'x-b', 'x-c', 'x-d'].map((tag, i) => ({ fileName: `assets/${tag}.js`, size: (4 + i) * 1024, imports: [], tag, entry: false }));
    const [problem] = checkBudget([chunks[0], chunks[1], ...many], [{ file: 'P.razor', tags: many.map((c) => ({ tag: c.tag, via: [] })) }], 40);
    assert.equal(problem.args[3], 'the entry 32.0 KB, <x-d> 7.0 KB (its own markup), <x-c> 6.0 KB (its own markup), <x-b> 5.0 KB (its own markup), 1 more');
    assert.match(format(problem), /^P\.razor\(1,1\): error LEVEE034: P\.razor loads 54\.0 KB of script, gzipped, over the web's 40 KB budget: the entry 32\.0 KB, <x-d> .*Fix: a web that must run it in the browser raises its budget/);
  });
});

describe('a fix, as a real problem shows it', () => {
  // The fix names the developer's own tag, identifiers and paths: pasted, the module it's pasted in has no problem left,
  // and it type-checks against the runtime's types, everything it uses declared where it's pasted.
  const fix = (problem) => format(problem).slice(format(problem).indexOf('Fix: '));
  const here = dirname(fileURLToPath(import.meta.url));
  const made = [];
  after(() => made.forEach((dir) => rmSync(dir, { recursive: true, force: true })));

  /** The pasted module, its problems none, and tsc over it in a web's ui/ as its build makes one, clean. */
  const builds = (file, code, what) => {
    assert.deepEqual(checkModule(code, file, what), [], code);
    const ui = join(mkdtempSync(join(tmpdir(), 'levee-pasted-')), 'ui');
    made.push(dirname(ui));
    mkdirSync(join(ui, '.levee'), { recursive: true });
    cpSync(join(here, '..', 'runtime'), join(ui, '.levee', 'runtime'), { recursive: true });
    cpSync(join(here, '..', 'tsconfig.base.json'), join(ui, '.levee', 'tsconfig.base.json'));
    writeFileSync(join(ui, '.levee', 'events.d.ts'), 'export {};\n');
    const tag = what.element;
    writeFileSync(join(ui, '.levee', 'elements.d.ts'), typeof tag === 'string'
      ? `export {};\ndeclare global {\n  interface HTMLElementTagNameMap {\n    '${tag}': InstanceType<typeof import('../src/elements/${tag}').default>;\n  }\n}\n`
      : 'export {};\n');
    symlinkSync(join(here, '..', 'node_modules'), join(ui, 'node_modules'), 'junction');
    writeFileSync(join(ui, 'package.json'), '{ "type": "module" }');
    writeFileSync(join(ui, 'tsconfig.json'), '{ "extends": "./.levee/tsconfig.base.json", "include": ["src"] }');
    mkdirSync(dirname(join(ui, file)), { recursive: true });
    writeFileSync(join(ui, file), code);
    assert.deepEqual(checkTypes(ui), { exit: 0, said: [] }, code);
  };

  /** The code a fix shows, which must be there and hold no placeholder. */
  const shown = (problem, pattern) => {
    const code = pattern.exec(fix(problem))?.[0];
    assert.ok(code, `${pattern} isn't in: ${fix(problem)}`);
    assert.doesNotMatch(code, /<[Yy]our/);
    return code;
  };

  const ticket = (body, imports = '') => `import { LeveeElement } from 'levee';${imports}

export default class XTicket extends LeveeElement {
  protected connected(): void {
    ${body}
  }
}
`;
  const inTicket = (body, imports) => ['src/elements/x-ticket.ts', ticket(body, imports), { element: 'x-ticket' }];

  it('LEVEE033 listens through the element, with the listener the module wrote, or passes its signal', () => {
    const wrong = "const onKey = (): void => {};\n    document.addEventListener('keydown', onKey);";
    const [problem] = element('x-ticket', ticket(wrong));
    assert.equal(problem.rule, 'WebGlobalListener');
    for (const pattern of [/this\.on\(document, 'keydown', onKey\)/, /document\.addEventListener\('keydown', onKey, \{ signal: this\.signal \}\)/]) {
      builds(...inTicket(wrong.replace("document.addEventListener('keydown', onKey)", shown(problem, pattern))));
    }
  });

  it("LEVEE033 outside an element takes the calling connection's signal", () => {
    const wrong = "export function watchKeys(onKey: () => void): void {\n  document.addEventListener('keydown', onKey);\n}\n";
    const [problem] = module(wrong);
    assert.equal(problem.rule, 'WebModuleListener');
    const parameter = shown(problem, /signal: AbortSignal/);
    const listen = shown(problem, /document\.addEventListener\('keydown', onKey, \{ signal \}\)/);
    builds('src/lib/keys.ts', wrong.replace('onKey: () => void)', `onKey: () => void, ${parameter})`).replace("document.addEventListener('keydown', onKey)", listen), {});
  });

  it('LEVEE031 clones the template the server rendered, in the element', () => {
    const wrong = "this.innerHTML = '<li>New</li>';";
    const [problem] = element('x-ticket', ticket(wrong));
    builds(...inTicket(shown(problem, /this\.append\(this\.querySelector\('template'\)!\.content\.cloneNode\(true\)\)/) + ';'));
  });

  it("LEVEE032 asks htmx for the URL the server rendered on the element, with the fetch's method", () => {
    for (const [wrong, rule, pattern] of [
      ['void fetch(this.dataset.url!);', 'WebFetches', /htmx\.ajax\('get', this\.dataset\.url!, \{ target: this \}\)/],
      ["void fetch('/tickets', { method: 'post' });", 'WebSends', /htmx\.ajax\('post', this\.dataset\.url!, \{ target: this \}\)/],
      ['navigator.sendBeacon(this.dataset.url!);', 'WebSends', /htmx\.ajax\('post', this\.dataset\.url!, \{ target: this \}\)/],
    ]) {
      const [problem] = element('x-ticket', ticket(wrong));
      assert.equal(problem.rule, rule, wrong);
      const imported = shown(problem, /import \{ htmx \} from 'levee'/);
      builds(...inTicket(`void ${shown(problem, pattern)};`, `\n${imported};`));
    }
    const [stream] = element('x-ticket', ticket("new EventSource('/tickets/live');"));
    assert.equal(stream.rule, 'WebStreams');
    assert.match(fix(stream), /<HxLive Stream="@<YourStreamUrl>">.*Push="@<YourEvent>"/);
  });

  it('a Vite rule shows no code that uses what it never declares', () => {
    // What a trial pasted and found undeclared; each is said in context now (this.signal, this.dataset.url, import { htmx }).
    for (const [name, rule] of Object.entries(rules)) {
      const said = rule.message.slice(rule.message.indexOf('Fix: '));
      assert.doesNotMatch(said, /\{\{ target \}\}|, url,|\btemplate\.content|\bhtmx\.ajax\((?![^)]*this\.dataset)|Chart\.register|dayjs\.extend|list\.append/, name);
      if (/\{\{ signal \}\}/.test(said)) assert.match(said, /\(signal: AbortSignal\)/, name);
      if (/\bhtmx\./.test(said)) assert.match(said, /import \{\{ htmx \}\} from 'levee'/, name);
    }
  });

  it('LEVEE030 deletes the declaration the build already makes, keeping what else the block declares', () => {
    const map = "  interface HTMLElementTagNameMap {\n    'x-ticket': XTicket;\n  }\n";
    const window = '  interface Window {\n    tickets: number;\n  }\n';
    const query = "const self: XTicket | null = document.querySelector('x-ticket');\n    this.hidden = self === null || window.tickets === 0;";
    const [problem] = element('x-ticket', `${ticket(query)}\ndeclare global {\n${map}${window}}\n`);
    assert.equal(problem.rule, 'WebElementTypes');
    assert.match(fix(problem), /^Fix: delete its HTMLElementTagNameMap \(and the declare global block around it, if nothing else is in it\)/);
    assert.match(format(problem), /so document\.querySelector\('x-ticket'\) is typed XTicket already\. Fix:/);
    builds('src/elements/x-ticket.ts', `${ticket(query)}\ndeclare global {\n${window}}\n`, { element: 'x-ticket' });
  });

  it('LEVEE029 names the element file its tag is', () => {
    const problem = module(`import XTicket from '../elements/x-ticket';\ncustomElements.define('x-ticket', XTicket);`).find((p) => p.rule === 'WebDefine');
    assert.match(format(problem), /the loader, which defines it the first time a page shows the tag x-ticket\. Fix: name the file for its tag, ui\/src\/elements\/x-ticket\.ts, and default-export its class/);
  });

  it('LEVEE026 imports the stylesheet from main.css by the path main.css reads it by', () => {
    assert.match(fix(checkCssImport('./money.css', 'src/lib/format.ts')), /@import "\.\/lib\/money\.css";/);
    assert.match(fix(checkCssImport('../styles/money.css', '/app/Web/ui/src/elements/x-money.ts')), /@import "\.\/styles\/money\.css";/);
    assert.match(fix(checkCssImport('some-lib/dist/table.css?inline', 'src/elements/x-table.ts')), /@import "some-lib\/dist\/table\.css";/);
  });

  it('LEVEE034 raises the budget to what the page loads', () => {
    const [problem] = checkBudget(
      [{ fileName: 'assets/main.js', size: 50 * 1024 + 1, imports: [], tag: null, entry: true }],
      [{ file: 'P.razor', tags: [] }],
      40,
    );
    assert.match(fix(problem), /levee\(\{ scriptBudget: 51 \}\)/);
  });
});

describe('messages', () => {
  it('are the descriptors, as MSBuild reads an error', () => {
    const [problem] = module(`let open = false;`);
    assert.match(format(problem), /^src\/lib\/money\.ts\(1,1\): error LEVEE028: src\/lib\/money\.ts runs let open = false; .*Fix: .*\(dotnet levee explain LEVEE028\)$/);
  });

  it('unescape doubled braces', () => assert.match(format({ rule: 'WebGlobalListener', file: 'f', line: 1, column: 1, args: ['f', 'document'] }), /\{ signal: this\.signal \}/));

  it('name every rule the checks raise', () => {
    const source = readFileSync(join(dirname(fileURLToPath(import.meta.url)), '..', 'checks.js'), 'utf8');
    for (const [, name] of source.matchAll(/(?:rule: |raise\()'(Web[A-Z]\w+)'/g)) assert.ok(rules[name], `rules.json has no ${name}`);
  });

  it('find tags in markup', () => assert.deepEqual(tagsIn('<x-money>\n<levee-toasts data-a>\n<div><x-a-b/>'), ['x-money', 'levee-toasts', 'x-a-b']));
});
