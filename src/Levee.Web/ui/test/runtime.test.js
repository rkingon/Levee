import assert from 'node:assert/strict';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, afterEach, before, beforeEach, describe, it } from 'node:test';
import { GlobalRegistrator } from '@happy-dom/global-registrator';
import { createServer } from 'vite';

// The runtime as a web's dev server serves it (import.meta.env.DEV, its modules transformed by Vite), in happy-dom: the
// element's lifecycle, the morph's policy and its development warnings, and htmx's view transitions, without a browser.
const ui = join(dirname(fileURLToPath(import.meta.url)), '..');

let server;
let LeveeElement;
let htmx;
let configureHtmx;
let quietSkips;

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
  ({ quietSkips } = await server.ssrLoadModule('/runtime/transitions.ts'));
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

/** XMLHttpRequest as htmx drives it, each request held until the test answers it. */
class HeldXhr {
  static sent = [];
  upload = { addEventListener() {} };
  #listeners = [];
  status = 0;
  response = '';
  responseURL = '';
  readyState = 0;
  #headers = {};
  open(method, url) {
    this.method = method.toUpperCase();
    this.url = url;
  }
  setRequestHeader() {}
  overrideMimeType() {}
  getAllResponseHeaders() {
    return Object.entries(this.#headers).map(([name, value]) => `${name}: ${value}`).join('\r\n');
  }
  getResponseHeader(name) {
    const key = Object.keys(this.#headers).find((h) => h.toLowerCase() === name.toLowerCase());
    return key === undefined ? null : this.#headers[key];
  }
  send() {
    HeldXhr.sent.push(this);
  }
  // As the browser aborts one: it says so, ends, and never loads after.
  abort() {
    if (this.aborted || this.readyState === 4) return;
    this.aborted = true;
    this.readyState = 4;
    this.onabort?.();
    for (const [name, listener] of this.#listeners) if (name === 'abort' || name === 'loadend') listener({ lengthComputable: false, loaded: 0, total: 0 });
  }
  addEventListener(name, listener) {
    this.#listeners.push([name, listener]);
  }
  answer(status, body, headers = {}) {
    if (this.aborted) return;
    this.status = status;
    this.response = body;
    this.responseURL = new URL(this.url, document.baseURI).href;
    this.#headers = headers;
    this.readyState = 4;
    this.onload?.();
    for (const [name, listener] of this.#listeners) if (name === 'loadend') listener({ lengthComputable: false, loaded: 0, total: 0 });
  }
}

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

  // happy-dom has no :modal, so a modal dialog kept open is held by the browser tests.
  it('brings a nonmodal dialog open or closed as the server rendered it, and morphs the rest of it', async () => {
    render('<div hx-ext="morph" id="region"><dialog id="opens" class="a"><p>Before</p></dialog><dialog id="shuts" open></dialog><dialog id="mine" data-client-owned="open"></dialog></div>');
    document.getElementById('mine').show();
    await tick();

    const said = await warnings(() => morph(document.getElementById('region'), '<dialog id="opens" class="b" open><p>After</p></dialog><dialog id="shuts"></dialog><dialog id="mine" data-client-owned="open"></dialog>'));

    const [opens, shuts, mine] = ['opens', 'shuts', 'mine'].map((id) => document.getElementById(id));
    assert.deepEqual([opens.open, shuts.open, mine.open], [true, false, true]);
    assert.equal(opens.getAttribute('class'), 'b');
    assert.equal(opens.textContent, 'After');
    assert.deepEqual(said, []);
  });
});

describe('a morph over the focused element', () => {
  it('brings a focused button to the server\'s text and URL, and keeps it focused', () => {
    render('<div hx-ext="morph" id="region"><button id="act" hx-post="/tickets/1/close">Close ticket</button></div>');
    document.getElementById('act').focus();

    morph(document.getElementById('region'), '<button id="act" hx-post="/tickets/1/reopen">Reopen ticket</button>');

    const button = document.getElementById('act');
    assert.equal(button.textContent, 'Reopen ticket');
    assert.equal(button.getAttribute('hx-post'), '/tickets/1/reopen');
    assert.equal(document.activeElement, button);
  });

  it('brings a focused link and a focused submit input to the server\'s, a submit\'s value being its label', () => {
    render('<div hx-ext="morph" id="region"><a id="go" href="/a">Open</a><input id="send" type="submit" value="Close ticket" /></div>');
    document.getElementById('go').focus();
    morph(document.getElementById('region'), '<a id="go" href="/b">Opened</a><input id="send" type="submit" value="Close ticket" />');
    document.getElementById('send').focus();
    morph(document.getElementById('region'), '<a id="go" href="/b">Opened</a><input id="send" type="submit" value="Reopen ticket" />');

    assert.equal(document.getElementById('go').getAttribute('href'), '/b');
    assert.equal(document.getElementById('go').textContent, 'Opened');
    assert.equal(document.getElementById('send').value, 'Reopen ticket');
  });

  it('keeps only what the reader is typing into a focused input or textarea, and morphs the rest of it', () => {
    render('<div hx-ext="morph" id="region"><input id="title" value="" class="a" /><textarea id="body" class="a"></textarea><input id="other" value="" /></div>');
    const [title, body, other] = ['title', 'body', 'other'].map((id) => document.getElementById(id));
    title.value = 'Half a tit';
    other.value = 'not focused';
    title.focus();

    morph(document.getElementById('region'), '<input id="title" value="Server" class="b" /><textarea id="body" class="b">Server</textarea><input id="other" value="Server" />');
    assert.equal(title.value, 'Half a tit');
    assert.equal(title.className, 'b');
    assert.equal(other.value, 'Server', 'a control the reader isn\'t in is the server\'s');

    body.value = 'Typing';
    body.focus();
    morph(document.getElementById('region'), '<input id="title" value="Server" class="c" /><textarea id="body" class="c">Server again</textarea><input id="other" value="Server" />');
    assert.equal(body.value, 'Typing');
    assert.equal(body.className, 'c');
    assert.equal(title.value, 'Server', 'left, the input is the server\'s again');
  });

  it('keeps what a focused select has picked, its options the server\'s', () => {
    render('<div hx-ext="morph" id="region"><select id="state"><option value="open" selected>Open</option><option value="closed">Closed</option></select></div>');
    const select = document.getElementById('state');
    select.value = 'closed';
    select.focus();

    morph(document.getElementById('region'), '<select id="state"><option value="open" selected>Open</option><option value="closed">Closed</option><option value="held">Held</option></select>');

    assert.equal(select.value, 'closed');
    assert.equal(select.options.length, 3);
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

// Before any test configures htmx again: each configuration adds the runtime's listeners once more.
describe('a region refreshed on purpose', () => {
  const sent = () => HeldXhr.sent.map((x) => `${x.method} ${x.url}`);
  const last = (request) => HeldXhr.sent.findLast((x) => `${x.method} ${x.url}` === request);
  const region = (url, inside = '', trigger = 'levee:refresh consume') =>
    `<div hx-get="${url}" hx-trigger="${trigger}" hx-swap="morph:innerHTML" hx-ext="morph" data-levee-region>${inside}</div>`;
  let XMLHttpRequest;

  beforeEach(() => {
    XMLHttpRequest = globalThis.XMLHttpRequest;
    globalThis.XMLHttpRequest = HeldXhr;
    HeldXhr.sent = [];
  });
  afterEach(() => {
    globalThis.XMLHttpRequest = XMLHttpRequest;
  });
  const shown = (html) => {
    render(html);
    htmx.process(document.body);
  };

  it('fetches the nearest region that refreshes, and only it', () => {
    shown(region('/outer', region('/inner', '<span id="in-inner"></span>') + '<div sse-swap="notes" hx-swap="morph:innerHTML" data-levee-region><span id="in-pushed"></span></div>'));

    htmx.trigger(document.getElementById('in-inner'), 'levee:refresh');
    assert.deepEqual(sent(), ['GET /inner']);

    // A pushed region, which its stream keeps, isn't one: the refresh is the region's around it.
    htmx.trigger(document.getElementById('in-pushed'), 'levee:refresh');
    assert.deepEqual(sent(), ['GET /inner', 'GET /outer']);
  });

  it("refreshes each region a write's answer names wherever the page shows it, its requester gone and its answer a 204", () => {
    shown(
      '<button id="write" hx-post="/acme/notes"></button>'
      + region('/acme/activity') + region('/globex/activity') + region('/acme/activity', '', 'load')
      + `<div id="pushed" hx-get="/acme/activity" hx-trigger="load" sse-swap="notes" data-levee-region></div>` + region('/acme/activity'),
    );
    HeldXhr.sent = [];
    document.getElementById('write').click();
    const write = last('POST /acme/notes');
    document.getElementById('write').remove();

    write.answer(204, '', { 'HX-Trigger': JSON.stringify({ 'levee/refresh-regions': { target: 'body', urls: ['/acme/activity'] } }) });

    assert.deepEqual(sent(), ['POST /acme/notes', 'GET /acme/activity', 'GET /acme/activity']);
  });

  it('reads a region again once a write into it overtook a read of it, and only then', () => {
    shown(region('/notes', '<p>before</p><button id="pin" hx-post="/pin" hx-target="closest [data-levee-region]" hx-swap="morph:innerHTML" hx-ext="morph"></button>'));
    const notes = document.querySelector('[data-levee-region]');
    const pin = () => document.getElementById('pin');

    // Alone, a write is answered with the region as it is after it.
    pin().click();
    last('POST /pin').answer(200, '<p>pinned</p><button id="pin" hx-post="/pin" hx-target="closest [data-levee-region]" hx-swap="morph:innerHTML" hx-ext="morph"></button>');
    assert.deepEqual(sent(), ['POST /pin']);

    htmx.trigger(notes, 'levee:refresh');
    const stale = last('GET /notes');
    pin().click();
    last('POST /pin').answer(200, '<p>pinned twice</p><button id="pin" hx-post="/pin" hx-target="closest [data-levee-region]" hx-swap="morph:innerHTML" hx-ext="morph"></button>');
    stale.answer(200, '<p>before the pin</p>');
    assert.deepEqual(sent(), ['POST /pin', 'GET /notes', 'POST /pin', 'GET /notes']);

    last('GET /notes').answer(200, '<p>pinned twice</p>');
    assert.equal(notes.textContent, 'pinned twice');
  });

  it('counts only what was sent, and refreshes asked for during a read are one more read', () => {
    shown(region('/notes', '<button id="pin" hx-post="/pin" hx-target="closest [data-levee-region]" hx-swap="morph:innerHTML" hx-ext="morph"></button>'));
    const notes = document.querySelector('[data-levee-region]');
    const cancel = (event) => event.preventDefault();
    document.addEventListener('htmx:beforeRequest', cancel, { once: true });
    document.getElementById('pin').click();
    assert.deepEqual(sent(), []);

    htmx.trigger(notes, 'levee:refresh');
    htmx.trigger(notes, 'levee:refresh');
    htmx.trigger(notes, 'levee:refresh');
    last('GET /notes').answer(200, '<button id="pin" hx-post="/pin" hx-target="closest [data-levee-region]" hx-swap="morph:innerHTML" hx-ext="morph"></button>');
    assert.deepEqual(sent(), ['GET /notes', 'GET /notes']);

    // The cancelled post left nothing behind: a write the trailing read overlapped still has the region read again.
    const trailing = HeldXhr.sent.at(-1);
    document.getElementById('pin').click();
    last('POST /pin').answer(200, '<button id="pin" hx-post="/pin" hx-target="closest [data-levee-region]" hx-swap="morph:innerHTML" hx-ext="morph"></button>');
    trailing.answer(200, '<button id="pin" hx-post="/pin" hx-target="closest [data-levee-region]" hx-swap="morph:innerHTML" hx-ext="morph"></button>');
    assert.deepEqual(sent(), ['GET /notes', 'GET /notes', 'POST /pin', 'GET /notes']);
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

describe('a view transition skipped', () => {
  /**
   * What reaches the page as a transition's promises reject with `reasons`: the rejections its handlers throw again. Each
   * promise is one whose handler the test calls, as a rejection would.
   */
  function reaching(reasons) {
    const handlers = {};
    const promise = (name) => ({ catch: (handler) => (handlers[name] = handler) });
    const doc = { startViewTransition: () => ({ updateCallbackDone: promise('updateCallbackDone'), ready: promise('ready'), finished: promise('finished') }) };
    quietSkips(doc);
    quietSkips(doc);
    doc.startViewTransition(() => {});
    const thrown = [];
    for (const [name, reason] of Object.entries(reasons)) {
      try {
        handlers[name](reason);
      } catch (again) {
        thrown.push(again);
      }
    }
    return thrown;
  }

  it('by a newer one or a navigation reaches the page as nothing', () => {
    assert.deepEqual(reaching({ ready: new DOMException('Transition was skipped', 'AbortError') }), []);
    assert.deepEqual(reaching({ ready: new DOMException('Transition was aborted because of invalid state', 'InvalidStateError') }), []);
  });

  it('because its swap failed still reaches the page, once', () => {
    const failure = new TypeError('the swap failed');

    assert.deepEqual(reaching({ updateCallbackDone: failure, ready: failure, finished: failure }), [failure]);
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
      ['/acme/notes/live?levee-resumes=1', true],
      ['/acme/notes/live?since=1&levee-resumes=1', true],
      ['/acme/notes/live?levee-resumes=1&levee-reopened=1', true],
    ]);
  });

  it("unpacks a resumable stream's run in order, and opens it anew from the run's position, or from none once it's forgotten", () => {
    const opened = [];
    const EventSource = globalThis.EventSource;
    globalThis.EventSource = class extends EventTarget {
      constructor(url) {
        super();
        opened.push(url);
      }
    };
    try {
      configureHtmx();
      const source = htmx.createEventSource('/acme/feed/live');
      render('<div id="live"></div>');
      document.getElementById('live').dispatchEvent(new CustomEvent('htmx:sseOpen', { bubbles: true, detail: { source } }));
      const heard = [];
      source.addEventListener('notes', (m) => heard.push(['notes', m.data, m.lastEventId]));
      source.addEventListener('count', (m) => heard.push(['count', m.data, m.lastEventId]));

      source.dispatchEvent(new MessageEvent('levee/run', {
        data: JSON.stringify([{ event: 'notes', data: '<p>1</p>' }, { event: 'count', data: '1' }, { event: 'notes', data: '<p>2</p>' }]),
        lastEventId: 'p1',
      }));
      htmx.createEventSource('/acme/feed/live');
      source.dispatchEvent(new MessageEvent('levee/run', { data: '[]', lastEventId: 'levee' }));
      htmx.createEventSource('/acme/feed/live');

      assert.deepEqual(heard.map((h) => h.join(' ')), ['notes <p>1</p> p1', 'count 1 p1', 'notes <p>2</p> p1']);
      assert.deepEqual(opened, [
        '/acme/feed/live?levee-resumes=1',
        '/acme/feed/live?levee-resumes=1&levee-reopened=1&levee-after=p1',
        '/acme/feed/live?levee-resumes=1&levee-reopened=1',
      ]);
    } finally {
      globalThis.EventSource = EventSource;
    }
  });

  it('opens a stream anew, from no position, once the element that followed it went', () => {
    const opened = [];
    const EventSource = globalThis.EventSource;
    globalThis.EventSource = class extends EventTarget {
      constructor(url) {
        super();
        opened.push(url);
      }
    };
    try {
      configureHtmx();
      render('<div id="live" sse-connect="/acme/gone/live"></div>');
      const source = htmx.createEventSource('/acme/gone/live');
      document.getElementById('live').dispatchEvent(new CustomEvent('htmx:sseOpen', { bubbles: true, detail: { source } }));
      source.dispatchEvent(new MessageEvent('levee/run', { data: '[]', lastEventId: 'p1' }));
      document.getElementById('live').dispatchEvent(new CustomEvent('htmx:beforeCleanupElement', { bubbles: true }));
      htmx.createEventSource('/acme/gone/live');

      assert.deepEqual(opened, ['/acme/gone/live?levee-resumes=1', '/acme/gone/live?levee-resumes=1']);
    } finally {
      globalThis.EventSource = EventSource;
    }
  });

  it("loads the page again on a resumable feed's reset, closing its stream", () => {
    configureHtmx();
    render('<div id="live"></div>');
    const source = new EventTarget();
    source.close = () => { source.closed = true; };
    document.getElementById('live').dispatchEvent(new CustomEvent('htmx:sseOpen', { bubbles: true, detail: { source } }));
    const reload = location.reload;
    let reloaded = 0;
    location.reload = () => { reloaded++; };
    try {
      source.dispatchEvent(new MessageEvent('levee:reset', { data: 'x' }));
      assert.deepEqual([reloaded, source.closed], [0, undefined]);
      source.dispatchEvent(new MessageEvent('levee/reset', { data: 'levee', lastEventId: 'levee' }));
      assert.deepEqual([reloaded > 0, source.closed], [true, true]);
    } finally {
      location.reload = reload;
    }
  });

  it("answers a recheck with the browser's cookies, and loads the page again once its caller changed", async () => {
    configureHtmx();
    render('<div id="live"></div>');
    const live = document.getElementById('live');
    const source = new EventTarget();
    source.close = () => { source.closed = true; };
    live.dispatchEvent(new CustomEvent('htmx:sseOpen', { bubbles: true, detail: { source } }));
    const fetched = [];
    const fetch = globalThis.fetch;
    globalThis.fetch = (url, init) => { fetched.push([String(url), init?.credentials]); return Promise.resolve(new Response(null, { status: 204 })); };
    const reload = location.reload;
    let reloaded = 0;
    location.reload = () => { reloaded++; };
    const failed = [];
    const heard = (event) => failed.push(event.detail?.code);
    document.addEventListener('levee:failed', heard);
    try {
      source.dispatchEvent(new MessageEvent('levee:recheck', { data: '/live/recheck?token=t1' }));
      source.dispatchEvent(new MessageEvent('levee:recheck', { data: 'https://elsewhere.test/live/recheck?token=t2' }));
      await Promise.resolve();
      // Each test configures htmx again, so each listener it added hears it: what's said, not how often.
      assert.deepEqual([...new Set(fetched.map((f) => f.join(' ')))], [`${new URL('/live/recheck?token=t1', document.baseURI).href} same-origin`]);

      source.dispatchEvent(new MessageEvent('levee:closed', { data: JSON.stringify({ code: 'access.denied' }) }));
      source.dispatchEvent(new MessageEvent('levee:closed', { data: JSON.stringify({ code: 'live.caller_changed' }) }));
      assert.deepEqual([[...new Set(failed)], reloaded > 0, source.closed], [['access.denied'], true, true]);
    } finally {
      globalThis.fetch = fetch;
      location.reload = reload;
      document.removeEventListener('levee:failed', heard);
    }
  });

  it('closes a stream whose subscription is done, showing nothing and loading nothing, and follows an event of the app named like it', () => {
    configureHtmx();
    render('<div id="live"></div>');
    const live = document.getElementById('live');
    const source = new EventTarget();
    source.close = () => { source.closed = true; };
    live.dispatchEvent(new CustomEvent('htmx:sseOpen', { bubbles: true, detail: { source } }));
    const reload = location.reload;
    let reloaded = 0;
    location.reload = () => { reloaded++; };
    const failed = [];
    const heard = (event) => failed.push(event.detail);
    document.addEventListener('levee:failed', heard);
    try {
      source.dispatchEvent(new MessageEvent('levee:completed', { data: 'completed' }));
      assert.equal(source.closed, undefined);

      source.dispatchEvent(new MessageEvent('levee/completed', { data: 'completed' }));
      assert.deepEqual([source.closed, reloaded, failed], [true, 0, []]);
    } finally {
      location.reload = reload;
      document.removeEventListener('levee:failed', heard);
    }
  });

  it('signs in again and back to the page once its session ended, told by its stream or by a recheck', async () => {
    configureHtmx();
    render('<div id="live"></div>');
    const live = document.getElementById('live');
    const opened = () => {
      const source = new EventTarget();
      source.close = () => { source.closed = true; };
      live.dispatchEvent(new CustomEvent('htmx:sseOpen', { bubbles: true, detail: { source } }));
      return source;
    };
    const fetch = globalThis.fetch;
    globalThis.fetch = () => Promise.resolve(new Response(null, { status: 401, headers: { 'Levee-Sign-In': '/sign-in' } }));
    const assign = location.assign;
    const went = [];
    location.assign = (url) => { went.push(String(url)); };
    history.replaceState(null, '', '/acme/notes?tab=2');
    try {
      const told = opened();
      told.dispatchEvent(new MessageEvent('levee:sign-in', { data: 'https://elsewhere.test/sign-in' }));
      told.dispatchEvent(new MessageEvent('levee:sign-in', { data: '/sign-in' }));
      const rechecked = opened();
      rechecked.dispatchEvent(new MessageEvent('levee:recheck', { data: '/live/recheck?token=t1' }));
      await new Promise((resolve) => setTimeout(resolve, 0));

      const back = new URL('/sign-in?returnUrl=%2Facme%2Fnotes%3Ftab%3D2', document.baseURI).href;
      assert.deepEqual([...new Set(went)], [back]);
      assert.deepEqual([told.closed, rechecked.closed], [true, true]);
    } finally {
      globalThis.fetch = fetch;
      location.assign = assign;
    }
  });

  it("signs in again on the app's own page under the web's path base, back to the page and its query", async () => {
    configureHtmx();
    render('<div id="live"></div>');
    const live = document.getElementById('live');
    const opened = () => {
      const source = new EventTarget();
      source.close = () => { source.closed = true; };
      live.dispatchEvent(new CustomEvent('htmx:sseOpen', { bubbles: true, detail: { source } }));
      return source;
    };
    const fetch = globalThis.fetch;
    globalThis.fetch = () => Promise.resolve(new Response(null, { status: 401, headers: { 'Levee-Sign-In': '/app/log-in' } }));
    const assign = location.assign;
    const went = [];
    location.assign = (url) => { went.push(String(url)); };
    history.replaceState(null, '', '/app/orders?tab=2');
    try {
      opened().dispatchEvent(new MessageEvent('levee:sign-in', { data: '/app/log-in' }));
      opened().dispatchEvent(new MessageEvent('levee:recheck', { data: '/app/live/recheck?token=t1' }));
      await new Promise((resolve) => setTimeout(resolve, 0));

      const back = new URL('/app/log-in?returnUrl=%2Fapp%2Forders%3Ftab%3D2', document.baseURI).href;
      assert.deepEqual(went, [back, back]);

      // A live region of the sign-in page itself: its stream ends, the page and where it goes back to stay.
      history.replaceState(null, '', '/app/log-in?returnUrl=%2Fapp%2Forders');
      const onPage = opened();
      onPage.dispatchEvent(new MessageEvent('levee:sign-in', { data: '/app/log-in' }));
      assert.deepEqual([went.length, onPage.closed], [2, true]);

      // The same page spelled in another case, as the server matches it.
      history.replaceState(null, '', '/app/LOG-IN?returnUrl=%2Fapp%2Forders');
      const respelled = opened();
      respelled.dispatchEvent(new MessageEvent('levee:sign-in', { data: '/app/log-in' }));
      assert.deepEqual([went.length, respelled.closed], [2, true]);
      history.replaceState(null, '', '/app/%C3%89TAPE');
      const escaped = opened();
      escaped.dispatchEvent(new MessageEvent('levee:sign-in', { data: '/app/%C3%A9tape' }));
      assert.deepEqual([went.length, escaped.closed], [2, true]);
      // A final sigma is a sigma to the server's match.
      history.replaceState(null, '', '/app/%CF%82');
      const sigma = opened();
      sigma.dispatchEvent(new MessageEvent('levee:sign-in', { data: '/app/%CE%A3' }));
      assert.deepEqual([went.length, sigma.closed], [2, true]);
      // An escape the server's path unescapes, and a character whose upper case is two.
      history.replaceState(null, '', '/app/sign%40in/%E1%BE%80');
      const unescaped = opened();
      unescaped.dispatchEvent(new MessageEvent('levee:sign-in', { data: '/app/sign@in/%E1%BE%88' }));
      assert.deepEqual([went.length, unescaped.closed], [2, true]);
      // A step beneath the app's own sign-in page, whose head the server names the page in, is on it already.
      const named = document.createElement('meta');
      named.name = 'levee-sign-in-again';
      named.content = '/app/log-in';
      named.dataset.base = '/app/';
      document.head.append(named);
      history.replaceState(null, '', '/app/Log-In/verify?flow=f1');
      const beneath = opened();
      beneath.dispatchEvent(new MessageEvent('levee:sign-in', { data: '/app/LOG-IN' }));
      assert.deepEqual([went.length, beneath.closed], [2, true]);
      // Sent to the page under another mount by case, as the proxy forwards it: another app's page.
      named.content = '/App/log-in';
      named.dataset.base = '/App/';
      history.replaceState(null, '', '/App/log-in/verify');
      opened().dispatchEvent(new MessageEvent('levee:sign-in', { data: '/app/log-in' }));
      assert.equal(went.at(-1), new URL('/app/log-in?returnUrl=%2FApp%2Flog-in%2Fverify', document.baseURI).href);
      named.remove();
      // Named by no page (a sibling, a page of Levee's beneath it, the provider's sign-in), a page beneath the path it's sent to goes there, as ever.
      history.replaceState(null, '', '/app/log-in/orders');
      opened().dispatchEvent(new MessageEvent('levee:sign-in', { data: '/app/log-in' }));
      assert.equal(went.at(-1), new URL('/app/log-in?returnUrl=%2Fapp%2Flog-in%2Forders', document.baseURI).href);
      went.splice(2);

      // A page whose path reads as another host's: signed in again with no way back to it.
      history.replaceState(null, '', `${location.origin}//elsewhere.test/orders?tab=2`);
      assert.equal(location.pathname, '//elsewhere.test/orders');
      opened().dispatchEvent(new MessageEvent('levee:sign-in', { data: '/app/log-in' }));
      assert.equal(went[2], new URL('/app/log-in', document.baseURI).href);

      // A dotless i is no i to the server's match, nor an escaped slash a slash: other pages, which go to sign in.
      history.replaceState(null, '', '/app/log-%C4%B1n');
      opened().dispatchEvent(new MessageEvent('levee:sign-in', { data: '/app/log-in' }));
      history.replaceState(null, '', '/app/log%2Fin');
      opened().dispatchEvent(new MessageEvent('levee:sign-in', { data: '/app/log/in' }));
      assert.equal(went.length, 5);
    } finally {
      globalThis.fetch = fetch;
      location.assign = assign;
    }
  });

  it("follows a boosted navigation's head as it commits: the page it brings is on the app's sign-in page as its own head says, never as the one it left", () => {
    configureHtmx();
    const live = (id) => {
      const source = new EventTarget();
      source.close = () => { source.closed = true; };
      document.getElementById(id).dispatchEvent(new CustomEvent('htmx:sseOpen', { bubbles: true, detail: { source } }));
      return source;
    };
    const page = (head, body) => `<!DOCTYPE html><html><head><title>t</title>${head}</head><body>${body}</body></html>`;
    const named = '<meta name="levee-sign-in-again" content="/app/log-in" data-base="/app/" />';
    const XMLHttpRequest = globalThis.XMLHttpRequest;
    globalThis.XMLHttpRequest = HeldXhr;
    HeldXhr.sent = [];
    const assign = location.assign;
    const went = [];
    location.assign = (url) => { went.push(String(url)); };
    try {
      // From a step beneath the app's sign-in page to a page that isn't one: its live region signs in again.
      document.head.insertAdjacentHTML('beforeend', named);
      history.replaceState(null, '', '/app/log-in/verify');
      render('<a id="away" href="/app/orders" hx-boost="true">orders</a>');
      htmx.process(document.body);
      document.getElementById('away').click();
      HeldXhr.sent.at(-1).answer(200, page('', '<div id="orders"></div><a id="back" href="/app/log-in/verify" hx-boost="true">verify</a>'));
      assert.equal(location.pathname, '/app/orders');
      assert.equal(document.head.querySelectorAll('meta[name="levee-sign-in-again"]').length, 0);
      live('orders').dispatchEvent(new MessageEvent('levee:sign-in', { data: '/app/log-in' }));
      assert.deepEqual(went, [new URL('/app/log-in?returnUrl=%2Fapp%2Forders', document.baseURI).href]);

      // And back into a step: on the sign-in page already, where it stays; only what the runtime reads is taken from its head.
      htmx.process(document.body);
      document.getElementById('back').click();
      HeldXhr.sent.at(-1).answer(200, page(named.replace('<meta ', '<meta data-other="x" '), '<div id="verify"></div>'));
      assert.equal(location.pathname, '/app/log-in/verify');
      const taken = document.head.querySelector('meta[name="levee-sign-in-again"]');
      assert.deepEqual(taken.getAttributeNames().sort(), ['content', 'data-base', 'name']);
      const onStep = live('verify');
      onStep.dispatchEvent(new MessageEvent('levee:sign-in', { data: '/app/log-in' }));
      assert.deepEqual([went.length, onStep.closed], [1, true]);

      // A navigation that never commits, and a boosted answer with no head of its own (a fragment into a region), leave it named.
      render('<div id="step"></div><a id="cancelled" href="/app/orders" hx-boost="true">orders</a>');
      htmx.process(document.body);
      document.addEventListener('htmx:beforeSwap', (event) => event.preventDefault(), { once: true });
      document.getElementById('cancelled').click();
      HeldXhr.sent.at(-1).answer(200, page('', '<div id="orders"></div>'));
      assert.equal(location.pathname, '/app/log-in/verify');
      document.body.dispatchEvent(new CustomEvent('htmx:beforeHistoryUpdate', {
        bubbles: true, detail: { boosted: true, xhr: { response: '<!-- The layout owns <head> --><p>Sent again.</p>' }, history: { type: 'push', path: '/app/log-in/verify?resend=1' } },
      }));
      assert.equal(document.head.querySelectorAll('meta[name="levee-sign-in-again"]').length, 1);
      const stillOnStep = live('step');
      stillOnStep.dispatchEvent(new MessageEvent('levee:sign-in', { data: '/app/log-in' }));
      assert.deepEqual([went.length, stillOnStep.closed], [1, true]);

      // A whole document is one still with comments before its doctype: boosted to, it names only what it brings.
      document.body.dispatchEvent(new CustomEvent('htmx:beforeHistoryUpdate', {
        bubbles: true, detail: { boosted: true, xhr: { response: `<!-- build 42 -->\n<!-- layout -->\n${page('', '<div id="orders"></div>')}` }, history: { type: 'push', path: '/app/orders' } },
      }));
      assert.equal(document.head.querySelectorAll('meta[name="levee-sign-in-again"]').length, 0);
    } finally {
      document.head.querySelectorAll('meta[name="levee-sign-in-again"]').forEach((meta) => meta.remove());
      globalThis.XMLHttpRequest = XMLHttpRequest;
      location.assign = assign;
    }
  });
});

describe('a rotated antiforgery token', () => {
  const rotate = (base, html) => {
    document.head.insertAdjacentHTML('beforeend', `<meta name="levee-antiforgery" content="t1" data-header="RequestVerificationToken" data-base="${base}">`);
    render(html);
    document.body.dispatchEvent(new CustomEvent('levee:antiforgery', { bubbles: true, detail: { token: 't2', field: '__RequestVerificationToken' } }));
    const configured = { verb: 'post', headers: {} };
    document.body.dispatchEvent(new CustomEvent('htmx:configRequest', { bubbles: true, detail: configured }));
    const tokens = Object.fromEntries([...document.querySelectorAll('input[name="__RequestVerificationToken"]')].map((i) => [i.dataset.case, i.value]));
    document.querySelector('meta[name="levee-antiforgery"]').remove();
    return { header: configured.headers.RequestVerificationToken, tokens };
  };
  const field = (name) => `<input type="hidden" name="__RequestVerificationToken" value="t1" data-case="${name}">`;

  it("reaches htmx's header and the field of every form that only posts to this web", () => {
    const { header, tokens } = rotate('/', `
      <form method="post" action="/a">${field('local')}</form>
      <form method="post" action="/b"><input type="hidden" id="__RequestVerificationToken" name="other" value="its-own"></form>
      <form id="owner" method="post" action="/c"></form>${field('outside its form')}`.replace('data-case="outside its form"', 'data-case="outside its form" form="owner"'));

    assert.equal(header, 't2');
    assert.deepEqual(tokens, { local: 't2', 'outside its form': 't2' });
    assert.equal(document.querySelector('input[name="other"]').value, 'its-own');
  });

  it('never reaches a form that can submit elsewhere or by GET', () => {
    const { tokens } = rotate('/portal/', `
      <form method="post" action="/portal/save">${field('mine')}</form>
      <form method="post" action="/billing/pay">${field('sibling app')}</form>
      <form method="post" action="/portalish/pay">${field('a path that only starts alike')}</form>
      <form method="post" action="https://pay.example/return">${field('another origin')}</form>
      <form method="get" action="/portal/search">${field('a GET form')}</form>
      <form method="post" action="/portal/save">${field('a GET submitter')}<button formmethod="get">Search</button></form>
      <form id="paid" method="post" action="/portal/save">${field('a submitter outside it')}</form>
      <button form="paid" formaction="https://pay.example/elsewhere">Pay</button>`);

    assert.deepEqual(tokens, {
      mine: 't2',
      'sibling app': 't1',
      'a path that only starts alike': 't1',
      'another origin': 't1',
      'a GET form': 't1',
      'a GET submitter': 't1',
      'a submitter outside it': 't1',
    });
  });

  it('reads each form as it submits, whatever its controls are named or however its path is spelled', () => {
    const { tokens } = rotate('/portal/', `
      <form method="post" action="/portal/save">${field('an image button by GET')}<input type="image" formmethod="get" alt="Go"></form>
      <form id="pictured" method="post" action="/portal/save">${field('an image button outside it')}</form>
      <input type="image" form="pictured" formaction="https://pay.example/elsewhere" alt="Pay">
      <form method="post" action="/portal/save"><input name="method" value="x"><input name="action" value="y">
        <input name="elements" value="z">${field('controls named like its own')}</form>
      <form method="post" action="/p%6Frtal/save">${field('its path spelled otherwise')}</form>
      <form method="post" action="/portal/save"><input name="__RequestVerificationToken" value="typed" data-case="a visible input of that name"></form>`);

    assert.deepEqual(tokens, {
      'an image button by GET': 't1',
      'an image button outside it': 't1',
      'controls named like its own': 't2',
      'its path spelled otherwise': 't2',
      'a visible input of that name': 'typed',
    });
  });
});

describe("a link that keeps the reader's place", () => {
  it('swaps in the page it names, its address pushed and its title taken, and never scrolls the window; a boosted link with no swap of its own does', () => {
    configureHtmx();
    const page = (title, body) => `<!DOCTYPE html><html><head><title>${title}</title></head><body>${body}</body></html>`;
    const XMLHttpRequest = globalThis.XMLHttpRequest;
    globalThis.XMLHttpRequest = HeldXhr;
    HeldXhr.sent = [];
    const scrolled = [];
    const [scrollTo, scrollIntoView] = [window.scrollTo, Element.prototype.scrollIntoView];
    window.scrollTo = (...at) => scrolled.push(['window', ...at]);
    Element.prototype.scrollIntoView = function (...at) {
      scrolled.push([this.id, ...at]);
    };
    try {
      history.replaceState(null, '', '/app/orders?tab=summary');
      render('<nav><a id="billing" href="/app/orders?tab=billing" hx-boost="true" hx-swap="innerHTML show:none" data-levee-keeps-place>Billing</a></nav><p>Summary</p>');
      htmx.process(document.body);
      document.getElementById('billing').click();
      const sent = HeldXhr.sent.at(-1);
      sent.answer(200, page('Billing', '<nav><a id="summary" href="/app/orders?tab=summary">Summary</a></nav><p id="tab">Billing</p>'));

      assert.equal(sent.method, 'GET');
      assert.equal(new URL(sent.url, document.baseURI).pathname + new URL(sent.url, document.baseURI).search, '/app/orders?tab=billing');
      assert.equal(location.pathname + location.search, '/app/orders?tab=billing');
      assert.equal(document.title, 'Billing');
      assert.equal(document.getElementById('tab')?.textContent, 'Billing');
      assert.deepEqual(scrolled, []);

      // Two tabs clicked in turn, both sent and neither aborted: answered in order or the other way round, the page shown
      // last is the one clicked last, its address pushed.
      const link = (id, tab) => `<a id="${id}" href="/app/orders?tab=${tab}" hx-boost="true" hx-swap="innerHTML show:none" data-levee-keeps-place>${tab}</a>`;
      for (const inOrder of [true, false]) {
        history.replaceState(null, '', '/app/orders?tab=summary');
        render(`<nav>${link('to-first', 'first')}${link('to-second', 'second')}</nav>`);
        htmx.process(document.body);
        document.getElementById('to-first').click();
        const first = HeldXhr.sent.at(-1);
        document.getElementById('to-second').click();
        const second = HeldXhr.sent.at(-1);
        assert.notEqual(first, second);
        for (const [sent, tab] of inOrder ? [[first, 'first'], [second, 'second']] : [[second, 'second'], [first, 'first']]) {
          sent.answer(200, page(tab, `<p id="tab">${tab}</p>`));
        }
        assert.equal(document.getElementById('tab')?.textContent, 'second', inOrder ? 'in order' : 'reversed');
        assert.equal(location.search, '?tab=second');
        assert.equal(first.aborted, undefined);
      }

      // The same navigation boosted as htmx's default swaps it: to the top, which is what the link's swap leaves out.
      render('<a id="plain" href="/app/orders?tab=summary" hx-boost="true">Summary</a>');
      htmx.process(document.body);
      document.getElementById('plain').click();
      HeldXhr.sent.at(-1).answer(200, page('Summary', '<p>Summary</p>'));
      assert.notDeepEqual(scrolled, []);
    } finally {
      globalThis.XMLHttpRequest = XMLHttpRequest;
      [window.scrollTo, Element.prototype.scrollIntoView] = [scrollTo, scrollIntoView];
    }
  });
});
