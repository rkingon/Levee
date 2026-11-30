import assert from 'node:assert/strict';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, before, beforeEach, describe, it } from 'node:test';
import { GlobalRegistrator } from '@happy-dom/global-registrator';
import { createServer } from 'vite';

// The runtime as a web's dev server serves it (import.meta.env.DEV, its modules transformed by Vite), in happy-dom: the
// element's lifecycle, the morph's policy and its development warnings, and htmx's view transitions, without a browser.
const ui = join(dirname(fileURLToPath(import.meta.url)), '..');

let server;
let LeveeElement;
let htmx;
let configureHtmx;

/** A tag no other test has defined. */
let tags = 0;
const define = (make) => {
  const tag = `x-t${++tags}`;
  customElements.define(tag, make(LeveeElement));
  return tag;
};

/** The body's markup, each element connected with its children there, as the browser parses a page (happy-dom's innerHTML connects first). */
const render = (html) => {
  const template = document.createElement('template');
  template.innerHTML = html;
  document.body.replaceChildren(template.content.cloneNode(true));
};

/** A morph of `target`'s children into `html`, as htmx swaps a response with hx-swap="morph:innerHTML" hx-ext="morph". */
const morph = (target, html) => htmx.swap(target, html, { swapStyle: 'morph:innerHTML' }, { contextElement: target });

/** What the runtime says in the console while `run` runs, and the microtasks after it, when a MutationObserver reports. */
async function warnings(run) {
  const said = [];
  const warn = console.warn;
  console.warn = (message) => said.push(String(message));
  try {
    await run();
    await new Promise((resolve) => setTimeout(resolve, 0));
  } finally {
    console.warn = warn;
  }
  return said;
}

/** Settles what a MutationObserver reports and a microtask queues, as the browser does between tasks. */
const tick = () => new Promise((resolve) => setTimeout(resolve, 0));

/**
 * moveBefore as the browser has it: the node moves without leaving, so a custom element that has connectedMoveCallback is
 * told it moved instead of being disconnected and connected. happy-dom has no moveBefore, so a test of that path installs
 * this; idiomorph uses moveBefore whenever the parent has it.
 */
function withMoveBefore() {
  const stack = window[Object.getOwnPropertySymbols(window).find((s) => s.description === 'customElementReactionStack')];
  const enqueue = stack.enqueueReaction;
  Element.prototype.moveBefore = function moveBefore(node, child) {
    const moved = [];
    stack.enqueueReaction = function (element, name, args) {
      if (typeof element.connectedMoveCallback === 'function' && (name === 'connectedCallback' || name === 'disconnectedCallback')) {
        if (name === 'connectedCallback') moved.push(element);
        return;
      }
      return enqueue.call(this, element, name, args);
    };
    try {
      this.insertBefore(node, child);
    } finally {
      stack.enqueueReaction = enqueue;
    }
    for (const element of moved) element.connectedMoveCallback();
  };
  return () => delete Element.prototype.moveBefore;
}

before(async () => {
  server = await createServer({
    root: ui,
    configFile: false,
    logLevel: 'silent',
    appType: 'custom',
    server: { middlewareMode: true, hmr: false, ws: false },
    ssr: { noExternal: true },
  });
  GlobalRegistrator.register({ url: 'http://localhost/' });
  // htmx finds hx-on attributes by XPath, which happy-dom lacks; none of these tests has one.
  globalThis.XPathEvaluator ??= class {
    createExpression() {
      return { evaluate: () => ({ iterateNext: () => null }) };
    }
  };
  ({ LeveeElement } = await server.ssrLoadModule('/runtime/element.ts'));
  ({ default: htmx } = await server.ssrLoadModule('htmx.org'));
  ({ configureHtmx } = await server.ssrLoadModule('/runtime/htmx.ts'));
  configureHtmx();
});

after(async () => {
  await GlobalRegistrator.unregister();
  await server.close();
});

beforeEach(() => {
  document.body.innerHTML = '';
});

/** An element that counts its connections and says whether the last one's signal ended. */
const counted = (Base) =>
  class extends Base {
    connections = 0;
    signals = [];
    connected(signal) {
      this.connections++;
      this.signals.push(signal);
    }
  };

describe('a move', () => {
  it('keeps the connection where the browser has moveBefore', () => {
    const restore = withMoveBefore();
    try {
      const tag = define(counted);
      render(`<div id="a"><${tag}></${tag}></div><div id="b"></div>`);
      const element = document.querySelector(tag);

      document.getElementById('b').moveBefore(element, null);

      assert.equal(element.parentElement.id, 'b');
      assert.equal(element.connections, 1, 'connected once: a move isn\'t leaving the page');
      assert.equal(element.signals[0].aborted, false);
    } finally {
      restore();
    }
  });

  it('is a disconnect and a connect where it doesn\'t, the first connection ended and a second begun', () => {
    const tag = define(counted);
    render(`<div id="a"><${tag}></${tag}></div><div id="b"></div>`);
    const element = document.querySelector(tag);

    document.getElementById('b').insertBefore(element, null);

    assert.equal(element.connections, 2);
    assert.equal(element.signals[0].aborted, true);
    assert.equal(element.signals[1].aborted, false);
  });

  it('by a morph reordering what it matched keeps the moved element connected, through moveBefore', () => {
    const restore = withMoveBefore();
    try {
      const tag = define(counted);
      render(`<div hx-ext="morph" id="list"><${tag} id="one"></${tag}><${tag} id="two"></${tag}></div>`);
      const [one, two] = document.querySelectorAll(tag);

      morph(document.getElementById('list'), `<${tag} id="two"></${tag}><${tag} id="one"></${tag}>`);

      assert.deepEqual([...document.querySelectorAll(tag)].map((e) => e.id), ['two', 'one']);
      assert.deepEqual([one.connections, two.connections], [1, 1]);
      assert.ok(one.signals.concat(two.signals).every((signal) => !signal.aborted));
    } finally {
      restore();
    }
  });

  it('by a morph without moveBefore reconnects the moved element, its first connection ended', () => {
    const tag = define(counted);
    render(`<div hx-ext="morph" id="list"><${tag} id="one"></${tag}><${tag} id="two"></${tag}></div>`);
    const [one, two] = document.querySelectorAll(tag);

    morph(document.getElementById('list'), `<${tag} id="two"></${tag}><${tag} id="one"></${tag}>`);

    const moved = [one, two].find((e) => e.connections > 1);
    assert.ok(moved, `one of them was moved by insertBefore: ${one.connections}, ${two.connections}`);
    assert.ok(moved.signals.slice(0, -1).every((signal) => signal.aborted), 'each connection but the last ended');
    assert.equal(moved.signals.at(-1).aborted, false);
  });
});

/** An element hosting a library that sizes the canvas the server rendered, as Chart.js does. */
const charted = (owns) => (Base) =>
  class extends Base {
    static owns = owns;
    connected() {
      const canvas = this.querySelector('canvas');
      canvas?.setAttribute('width', '640');
      canvas?.setAttribute('style', 'display: block');
    }
  };

describe('what an element owns', () => {
  it('is written into data-client-owned as it connects, beside what the server named', () => {
    const tag = define(charted('children'));
    render(`<${tag} data-client-owned="hidden"><canvas></canvas></${tag}>`);

    assert.equal(document.querySelector(tag).getAttribute('data-client-owned'), 'hidden children');
  });

  it('is left by a morph: the children a library built, and the attribute that says so, which the server never renders', async () => {
    const tag = define(charted('children'));
    render(`<div hx-ext="morph" id="region"><${tag} id="chart" data-points="1"><canvas></canvas></${tag}></div>`);
    await tick();

    const said = await warnings(() => morph(document.getElementById('region'), `<${tag} id="chart" data-points="2"><canvas></canvas></${tag}>`));

    const chart = document.getElementById('chart');
    assert.equal(chart.querySelector('canvas').getAttribute('width'), '640');
    assert.equal(chart.getAttribute('data-points'), '2', 'the server still renders the attributes it doesn\'t own');
    assert.equal(chart.getAttribute('data-client-owned'), 'children');
    assert.deepEqual(said, []);
  });
});

describe('in development, a morph over what a script changed', () => {
  it('is said once per element, naming it and its Fix', async () => {
    const tag = define(charted(''));
    render(`<div hx-ext="morph" id="region"><${tag} id="chart"><canvas></canvas></${tag}></div>`);
    await tick();

    const said = await warnings(() => morph(document.getElementById('region'), `<${tag} id="chart"><canvas></canvas></${tag}>`));
    const again = await warnings(() => morph(document.getElementById('region'), `<${tag} id="chart"><canvas></canvas></${tag}>`));

    assert.equal(said.length, 1);
    assert.match(said[0], new RegExp(`^<${tag}> was changed by script \\(the (width|style) of a <canvas> in it\\)`));
    assert.match(said[0], /Fix: declare what the element owns, static override readonly owns = 'children'/);
    assert.equal(document.querySelector('canvas').hasAttribute('width'), false, 'the morph still brings it to the server\'s markup');
    assert.deepEqual(again, [], 'once per element');
  });

  it('is said for text a script wrote, and for a node it added', async () => {
    const text = define((Base) =>
      class extends Base {
        connected() {
          this.querySelector('time').textContent = '3 minutes ago';
        }
      },
    );
    const adds = define((Base) =>
      class extends Base {
        connected() {
          this.append(document.createElement('span'));
        }
      },
    );
    render(`<div hx-ext="morph" id="region"><${text} id="t"><time>09:00</time></${text}><${adds} id="a"></${adds}></div>`);
    await tick();

    const said = await warnings(() => morph(document.getElementById('region'), `<${text} id="t"><time>09:00</time></${text}><${adds} id="a"></${adds}>`));

    assert.equal(said.length, 2);
    assert.match(said[0], new RegExp(`^<${text}> was changed by script \\(text it wrote in a <time>\\)`));
    assert.match(said[1], new RegExp(`^<${adds}> was changed by script \\(a <span> it added\\)`));
  });

  it("isn't said for what a swap changed, an element's owned attributes, or htmx's classes", async () => {
    const tag = define((Base) =>
      class extends Base {
        connected() {
          this.setAttribute('aria-expanded', 'true');
        }
      },
    );
    render(`<div hx-ext="morph" id="region"><${tag} id="menu" data-client-owned="aria-expanded"><div id="inner"></div><p id="busy"></p></${tag}></div>`);
    await tick();

    const said = await warnings(async () => {
      htmx.swap(document.getElementById('inner'), '<p>from the server</p>', { swapStyle: 'innerHTML' }, { contextElement: document.getElementById('inner') });
      document.getElementById('busy').classList.add('htmx-request');
      await tick();
      morph(document.getElementById('region'), `<${tag} id="menu" data-client-owned="aria-expanded"><div id="inner"></div><p id="busy"></p></${tag}>`);
    });

    assert.deepEqual(said, []);
    assert.equal(document.getElementById('menu').getAttribute('aria-expanded'), 'true');
    assert.equal(document.getElementById('inner').innerHTML, '', 'the morph brought the swapped content back to the server\'s');
  });
});

describe('view transitions', () => {
  it('are htmx\'s for every swap, unless the web turned them off', () => {
    assert.equal(htmx.config.globalViewTransitions, true);
    document.head.innerHTML = '<meta name="levee-view-transitions" content="off" />';
    try {
      configureHtmx();
      assert.equal(htmx.config.globalViewTransitions, false);
    } finally {
      document.head.innerHTML = '';
      configureHtmx();
    }
  });

  it('are skipped for a reader who asked for less motion', () => {
    const matchMedia = window.matchMedia;
    const transition = () => document.dispatchEvent(new CustomEvent('htmx:beforeTransition', { cancelable: true }));
    try {
      window.matchMedia = (query) => ({ matches: query === '(prefers-reduced-motion: reduce)', media: query });
      configureHtmx();
      assert.equal(transition(), false, 'the transition is cancelled, so htmx swaps at once');
    } finally {
      window.matchMedia = matchMedia;
    }
  });
});

describe("a live page's stream", () => {
  it('opened anew by htmx (its EventSource closed) says so, so the server brings the page up to date', () => {
    const opened = [];
    const EventSource = globalThis.EventSource;
    globalThis.EventSource = class {
      constructor(url, init) {
        opened.push([url, init?.withCredentials]);
      }
    };
    try {
      configureHtmx();
      htmx.createEventSource('/acme/notes/live');
      htmx.createEventSource('/acme/notes/live?since=1');
      htmx.createEventSource('/acme/notes/live');
    } finally {
      globalThis.EventSource = EventSource;
    }
    assert.deepEqual(opened, [
      ['/acme/notes/live', true],
      ['/acme/notes/live?since=1', true],
      ['/acme/notes/live?levee-reopened=1', true],
    ]);
  });
});
