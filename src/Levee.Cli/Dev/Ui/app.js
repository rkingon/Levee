// dev ui: reads the collector's routes, as the CLI does, and renders every value as text. Nothing here is the app's code.

const main = document.getElementById('main');
const nav = document.getElementById('nav');

const sections = [
  ['traces', 'Traces'],
  ['inbox', 'Inbox'],
  ['jobs', 'Jobs'],
  ['catalog', 'Catalog'],
  ['diagram', 'Diagram'],
  ['signin', 'Sign in'],
  ['playground', 'Playground'],
  ['settings', 'Settings'],
];

// ---- DOM: text nodes only; a value from the collector is never markup.

function h(tag, props, ...children) {
  const element = document.createElement(tag);
  for (const [key, value] of Object.entries(props ?? {})) {
    if (value === null || value === undefined || value === false) continue;
    if (key === 'class') element.className = value;
    else if (key.startsWith('on')) element.addEventListener(key.slice(2), value);
    else element.setAttribute(key, value === true ? '' : String(value));
  }
  append(element, children);
  return element;
}

function append(element, children) {
  for (const child of children.flat(Infinity)) {
    if (child === null || child === undefined || child === false) continue;
    element.append(child instanceof Node ? child : document.createTextNode(String(child)));
  }
  return element;
}

function show(...children) {
  main.replaceChildren();
  append(main, children);
}

const link = (href, text) => h('a', { href }, text);
const when = (at) => (at ? new Date(at).toLocaleString() : '');
const ms = (n) => (typeof n === 'number' ? `${n < 10 ? n.toFixed(1) : Math.round(n)} ms` : '');
const facts = (pairs) => h('dl', { class: 'facts' }, pairs.filter(([, v]) => v !== null && v !== undefined && v !== '').map(([k, v]) => [h('dt', null, k), h('dd', null, v)]));
const refusal = (error) => h('div', { class: 'refusal', role: 'alert' }, error instanceof Refusal ? `${error.status}: ${error.message}` : String(error));
const status = (s) => h('span', { class: `status ${s}` }, s);
const short = (id) => (id && id.length > 12 ? `${id.slice(0, 12)}…` : id);

// ---- The collector: same origin, its session cookie; a change carries the session's antiforgery header.

class Refusal extends Error {
  constructor(status, message) {
    super(message);
    this.status = status;
  }
}

let antiforgery = null;
// The view being shown: the next one aborts its reads, so an answer it was waiting on, arriving late, never replaces the next.
let routing = null;
let antiforgeryHeader = 'X-Levee-Antiforgery';

async function read(response) {
  const text = await response.text();
  let body = text;
  try {
    body = text ? JSON.parse(text) : null;
  } catch {
    // Mermaid's source and the like are text.
  }
  if (!response.ok) throw new Refusal(response.status, (body && body.message) || text || response.statusText);
  return body;
}

async function get(path) {
  return read(await fetch(path, { credentials: 'same-origin', signal: routing?.signal, headers: { Accept: 'application/json, text/plain' } }));
}

function change(method, path, body) {
  return changeText(method, path, body === undefined ? undefined : JSON.stringify(body));
}

// A body already JSON, sent as it's written.
async function changeText(method, path, text) {
  if (!antiforgery) await session();
  const headers = { [antiforgeryHeader]: antiforgery };
  if (text !== undefined) headers['Content-Type'] = 'application/json';
  return read(await fetch(path, { method, credentials: 'same-origin', headers, body: text }));
}

async function session() {
  const s = await get('/session');
  antiforgery = s.antiforgery;
  antiforgeryHeader = s.header;
}

// What an answer may grow to indented: indentation grows with depth, so an answer nested deep enough past it is shown as sent.
const indentBudget = 2 * 1024 * 1024;

// JSON indented from its own text, never through JS values: a number past 2^53 shows as it was sent, not another one.
function indented(text) {
  const parts = [];
  let size = 0;
  let depth = 0;
  let inString = false;
  let escaped = false;
  // A bracket just opened: its line break waits on what follows, so an empty one stays [] or {}.
  let opened = false;
  const put = (s) => {
    parts.push(s);
    size += s.length;
  };
  const line = () => put(`\n${'  '.repeat(depth)}`);
  for (const c of text) {
    if (inString) {
      put(c);
      if (escaped) escaped = false;
      else if (c === '\\') escaped = true;
      else if (c === '"') inString = false;
    } else if (c === ' ' || c === '\t' || c === '\n' || c === '\r') {
      continue;
    } else if (c === '}' || c === ']') {
      depth--;
      if (!opened) line();
      opened = false;
      put(c);
    } else {
      if (opened) line();
      opened = false;
      if (c === '"') {
        inString = true;
        put(c);
      } else if (c === '{' || c === '[') {
        depth++;
        put(c);
        opened = true;
      } else if (c === ',') {
        put(c);
        line();
      } else {
        put(c === ':' ? ': ' : c);
      }
    }
    if (size > indentBudget) return text;
  }
  return parts.join('');
}

const query = (params) => {
  const q = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) if (v !== null && v !== undefined && v !== '') q.set(k, v);
  const text = q.toString();
  return text ? `?${text}` : '';
};

// ---- The run: its Hosts and webs, as dev lists them.

async function run() {
  const r = await get('/run');
  document.getElementById('root').textContent = r.root;
  const runnables = r.launches.flatMap((l) => l.runnables);
  const byName = (list) => [...new Map(list.map((x) => [x.name.toLowerCase(), x])).values()].sort((a, b) => a.name.localeCompare(b.name));
  return {
    hosts: byName(runnables.filter((x) => !x.web)),
    callable: byName(runnables.filter((x) => !x.web && x.listens && x.development && x.url)),
    webs: byName(runnables.filter((x) => x.web && x.url)),
  };
}

function picker(label, names, chosen, onchange) {
  if (names.length < 2) return null;
  return h('label', null, label, h('select', { onchange: (e) => onchange(e.target.value) },
    names.map((n) => h('option', { value: n, selected: n === chosen }, n))));
}

// ---- The trace viewer a traceId links out to (Aspire's dashboard, an OTel UI): the app's, so kept in this browser.

const viewerKey = 'levee.traceViewer';
const defaultViewer = 'http://localhost:18888/traces/detail/{traceId}';

function viewerUrl(traceId) {
  if (!/^[0-9a-f]{32}$/.test(traceId ?? '')) return null;
  const template = localStorage.getItem(viewerKey) ?? defaultViewer;
  return validViewer(template) ? template.replace('{traceId}', traceId) : null;
}

function validViewer(template) {
  if (!template.includes('{traceId}')) return false;
  try {
    const url = new URL(template.replace('{traceId}', '0'.repeat(32)));
    return url.protocol === 'http:' || url.protocol === 'https:';
  } catch {
    return false;
  }
}

// ---- Views

async function traces(params) {
  const operation = params.get('operation') ?? '';
  const refused = params.get('refused') === '1';
  const linked = params.get('linked') ?? '';
  const filter = h('form', { class: 'bar', onsubmit: (e) => {
    e.preventDefault();
    const f = new FormData(e.target);
    go(`#/traces${query({ operation: f.get('operation'), refused: f.get('refused') ? '1' : '' })}`);
  } },
  h('input', { name: 'operation', placeholder: 'operation', value: operation }),
  h('label', null, h('input', { type: 'checkbox', name: 'refused', checked: refused }), 'not ok only'),
  h('button', { type: 'submit' }, 'Refresh'));
  const list = await get(`/traces${query({ last: 200, operation, status: refused ? 'refused,failed' : '', linked })}`);
  show(
    h('h1', null, 'Traces'),
    filter,
    operation ? h('p', { class: 'note' }, `Calls named ${operation}, from any Host.`) : null,
    linked ? h('p', { class: 'note' }, 'Calls linked to ', link(`#/traces/${linked}`, short(linked)), ' (the attempts of what it enqueued).') : null,
    list.length === 0 ? h('p', { class: 'muted' }, 'No calls yet. Each call a Host makes under dotnet levee dev lands here.') : h('table', null,
      h('tr', null, ['when', 'status', 'took', 'operation', 'kind', 'entry', 'who', 'call'].map((t) => h('th', null, t))),
      list.map((t) => h('tr', null,
        h('td', null, when(t.startedAt)),
        h('td', null, status(t.outcome.status)),
        h('td', null, ms(t.durationMs)),
        h('td', { class: 'mono' }, t.operation),
        h('td', null, t.kind),
        h('td', null, t.entry),
        h('td', null, who(t.principal)),
        h('td', { class: 'mono' }, link(`#/traces/${t.callId}`, short(t.callId)))))));
}

const who = (p) => [p.kind, p.subject, p.scope ? `in ${p.scope}` : null, p.holder ? `holding ${p.holder}` : null].filter(Boolean).join(' ');

async function trace(callId) {
  const [t, linked] = await Promise.all([get(`/traces/${encodeURIComponent(callId)}`), get(`/traces${query({ last: 1000, linked: callId })}`)]);
  const started = Date.parse(t.startedAt);
  const total = Math.max(t.durationMs, 0.001);
  const viewer = viewerUrl(t.traceId);
  show(
    h('h1', null, t.operation, ' ', status(t.outcome.status)),
    facts([
      ['call', h('span', { class: 'mono' }, t.callId)],
      ['kind', t.kind],
      ['entry', t.entry],
      ['who', who(t.principal)],
      ['started', when(t.startedAt)],
      ['took', ms(t.durationMs)],
      ['sent from', t.parentCallId ? link(`#/traces/${t.parentCallId}`, t.parentCallId) : null],
      ['enqueued by', t.linkedCallId ? link(`#/traces/${t.linkedCallId}`, t.linkedCallId) : null],
      ['trace', t.traceId ? [h('span', { class: 'mono' }, t.traceId), ' ', viewer ? h('a', { href: viewer, target: '_blank', rel: 'noopener noreferrer' }, 'open in the trace viewer') : null] : null],
    ]),
    t.outcome.status === 'ok' ? null : h('div', { class: 'refusal' },
      facts([['code', t.outcome.errorCode], ['refused by', t.outcome.rule], ['message', t.outcome.message], ['threw', t.outcome.thrown], ['fix', t.outcome.fix]])),
    h('h2', null, 'Steps'),
    t.steps.length === 0 ? h('p', { class: 'muted' }, 'None recorded.') : h('div', { class: 'steps' }, t.steps.map((s) => {
      const offset = Math.max(0, Date.parse(s.at) - started);
      const bar = h('div', { class: 'bar' });
      bar.style.left = `${Math.min(100, (offset / total) * 100)}%`;
      bar.style.width = `${Math.min(100, (s.durationMs / total) * 100)}%`;
      const call = s.call ? ` ${s.call.provider}.${s.call.action} ${s.call.replayed ? 'replayed' : s.call.disposition}${s.call.status ? ` ${s.call.status}` : ''}` : '';
      return [
        h('span', { class: 'mono', title: s.detail ?? '' }, s.name, call ? h('span', { class: 'muted' }, call) : null),
        h('div', { class: 'track' }, bar),
        h('span', { class: 'muted' }, ms(s.durationMs)),
      ];
    })),
    t.steps.some((s) => s.detail) ? h('table', null, t.steps.filter((s) => s.detail).map((s) => h('tr', null, h('td', null, s.name), h('td', null, s.detail)))) : null,
    h('h2', null, `SQL (${t.sql.length})`),
    t.sql.map((q) => h('div', null,
      h('div', { class: 'muted' }, ms(q.durationMs), q.rows !== undefined && q.rows !== null ? `, ${q.rows} rows` : '', q.role ? `, as ${q.role}` : ''),
      h('pre', null, q.text ?? '(its text withheld: Levee couldn\'t strip its literals safely)'))),
    t.enqueued.length ? [h('h2', null, 'Enqueued'), h('ul', null, t.enqueued.map((e) => h('li', null, `${e.kind} ${e.name}`)))] : null,
    linked.length ? [h('h2', null, 'Attempts of what it enqueued'), h('table', null, linked.map((a) => h('tr', null,
      h('td', null, when(a.startedAt)), h('td', null, status(a.outcome.status)), h('td', { class: 'mono' }, a.operation),
      h('td', { class: 'mono' }, link(`#/traces/${a.callId}`, short(a.callId))))))] : null,
  );
}

async function inbox(params) {
  const to = params.get('to') ?? '';
  const channel = params.get('channel') ?? '';
  const list = await get(`/sends${query({ last: 200, to, channel })}`);
  show(
    h('h1', null, 'Inbox'),
    h('form', { class: 'bar', onsubmit: (e) => {
      e.preventDefault();
      const f = new FormData(e.target);
      go(`#/inbox${query({ to: f.get('to'), channel: f.get('channel') })}`);
    } },
    h('input', { name: 'to', placeholder: 'to', value: to }),
    h('select', { name: 'channel' }, ['', 'email', 'sms', 'push', 'webhook', 'other'].map((c) => h('option', { value: c, selected: c === channel }, c || 'any channel'))),
    h('button', { type: 'submit' }, 'Refresh')),
    list.length === 0 ? h('p', { class: 'muted' }, 'Nothing captured yet. A declared delivery a Host makes under dotnet levee dev lands here.') : h('table', null,
      h('tr', null, ['when', 'channel', 'to', 'subject', 'by'].map((t) => h('th', null, t))),
      list.map((s) => h('tr', null,
        h('td', null, when(s.at)),
        h('td', null, s.channel),
        h('td', null, s.to.join(', ')),
        h('td', null, link(`#/inbox/${encodeURIComponent(s.id)}`, s.codeBearing ? '(a code: open to show it)' : (s.subject || '(no subject)'))),
        h('td', { class: 'mono' }, `${s.provider}.${s.action}`)))));
}

async function send(id) {
  const s = await get(`/sends/${encodeURIComponent(id)}`);
  const body = h('div');
  const head = facts([
    ['to', s.to.join(', ')],
    ['channel', s.channel],
    ['by', h('span', { class: 'mono' }, `${s.provider}.${s.action}`)],
    ['at', when(s.at)],
    ['call', link(`#/traces/${s.callId}`, s.callId)],
  ]);
  if (s.codeBearing) {
    const reveal = h('button', { onclick: async () => {
      reveal.disabled = true;
      try {
        // /codes answers every code-bearing send to the recipient: only this one is shown.
        const mine = (await get(`/codes${query({ to: s.to[0] })}`)).find((c) => c.id === s.id);
        body.replaceChildren(mine
          ? append(h('div'), [h('h2', null, mine.subject ?? ''), mine.text ? h('pre', null, mine.text) : null, mine.html ? [h('p', { class: 'muted' }, 'Its HTML, as text:'), h('pre', null, mine.html)] : null])
          : h('p', { class: 'muted' }, 'It has left the collector\'s ring.'));
      } catch (e) {
        body.replaceChildren(refusal(e));
      }
    } }, 'Show the code');
    append(body, [h('p', { class: 'note' }, 'A sign-in code, magic link or invitation: listed without its subject or body.'), reveal]);
  } else {
    append(body, [
      h('h2', null, s.subject ?? '(no subject)'),
      s.text ? h('pre', null, s.text) : null,
      // An empty sandbox: no script, no same origin, no navigation of this page; its own CSP besides.
      s.html ? h('iframe', { class: 'send', sandbox: '', referrerpolicy: 'no-referrer', title: 'The delivery\'s HTML', src: `/sends/${encodeURIComponent(s.id)}/html` }) : null,
    ]);
  }
  show(h('h1', null, 'A delivery'), head, body);
}

async function jobs(params) {
  const state = params.get('state') ?? 'pending,running,failed,dead,cancelled';
  const list = await get(`/jobs${query({ state, last: 200 })}`);
  const choices = [['pending,running,failed,dead,cancelled', 'all but completed'], ['failed,dead', 'failed and dead'], ['stuck', 'stuck'], ['pending', 'pending'], ['running', 'running'], ['completed', 'completed']];
  show(
    h('h1', null, 'Jobs'),
    h('div', { class: 'bar' },
      h('select', { onchange: (e) => { location.hash = `#/jobs${query({ state: e.target.value })}`; } },
        choices.map(([v, t]) => h('option', { value: v, selected: v === state }, t))),
      h('button', { onclick: () => route() }, 'Refresh')),
    list.truncated ? h('p', { class: 'note' }, 'The scan for stuck jobs stopped at its cap: there may be more.') : null,
    list.jobs.length === 0 ? h('p', { class: 'muted' }, 'None.') : h('table', null,
      h('tr', null, ['id', 'state', 'what', 'queue', 'attempt', 'created'].map((t) => h('th', null, t))),
      list.jobs.map((j) => h('tr', null,
        h('td', { class: 'mono' }, link(`#/jobs/${j.id}`, String(j.id))),
        h('td', null, status(j.state), j.stuck ? h('span', { class: 'status failed' }, ' stuck') : null),
        h('td', { class: 'mono' }, j.operation ?? j.process ?? j.kind),
        h('td', null, j.queue),
        h('td', null, `${j.attempt}/${j.maxAttempts}`),
        h('td', null, when(j.createdAt))))),
    h('p', { class: 'muted' }, `Stuck: running, with no sign of its run for ${Math.round(list.stuckAfterSeconds / 60)} minutes. A suspicion, not a verdict.`));
}

async function job(id) {
  const j = await get(`/jobs/${encodeURIComponent(id)}`);
  const result = h('div');
  // An id past what a number holds exactly would retry another job.
  const retry = Number.isSafeInteger(j.id) && String(j.id) === id ? h('button', { class: 'primary', onclick: async () => {
    retry.disabled = true;
    try {
      // Only a running job's attempt is named, as served and never through Date (its microseconds would be cut): the
      // collector takes a named attempt as a rescue of it alone, so one that finished since isn't run again.
      await change('POST', `/jobs/${id}/retry${j.state === 'running' ? query({ attemptedAt: j.attemptedAt }) : ''}`);
      route();
    } catch (e) {
      result.replaceChildren(refusal(e));
      retry.disabled = false;
    }
  } }, 'Retry') : h('span', { class: 'muted' }, 'Retry it with dotnet levee dev jobs retry ', id);
  show(
    h('h1', null, `Job ${id} `, status(j.state), j.stuck ? h('span', { class: 'status failed' }, ' stuck') : null),
    facts([
      ['what', h('span', { class: 'mono' }, j.operation ?? j.process ?? j.kind)],
      ['queue', j.queue],
      ['attempt', `${j.attempt}/${j.maxAttempts}`],
      ['created', when(j.createdAt)],
      ['scheduled', when(j.scheduledAt)],
      ['attempted', when(j.attemptedAt)],
      ['last seen', when(j.lastSeenAt)],
      ['finalized', when(j.finalizedAt)],
      ['enqueued by', j.linkedCallId ? [link(`#/traces/${j.linkedCallId}`, j.linkedCallId), ' · ', link(`#/traces?linked=${j.linkedCallId}`, 'its attempts')] : null],
    ]),
    retry, result,
    h('h2', null, 'Failed attempts'),
    (j.attempts ?? []).length === 0 ? h('p', { class: 'muted' }, 'None.') : h('table', null,
      h('tr', null, ['attempt', 'at', 'ended', 'threw', 'code', 'call'].map((t) => h('th', null, t))),
      j.attempts.map((a) => h('tr', null,
        h('td', null, a.attempt), h('td', null, when(a.at)), h('td', null, a.end), h('td', { class: 'mono' }, a.exception ?? ''),
        h('td', { class: 'mono' }, a.code ?? ''), h('td', { class: 'mono' }, a.trace ? link(`#/traces/${a.trace}`, short(a.trace)) : '')))));
}

const evidence = (e, each = (v) => (Array.isArray(v) ? v.join(', ') || 'none' : String(v ?? 'none'))) =>
  e.known ? [each(e.value), ' ', h('span', { class: 'muted' }, `(${e.source})`)] : h('span', { class: 'muted' }, `unknown (${e.source})`);

async function hostChosen(params, section) {
  const { hosts } = await run();
  const names = hosts.map((x) => x.name);
  const host = params.get('host') ?? names[0] ?? null;
  const choose = picker('Host', names, host, (v) => { location.hash = `#/${section}${query({ ...Object.fromEntries(params), host: v })}`; });
  return { host, choose, none: names.length === 0 };
}

async function catalog(params) {
  const { host, choose, none } = await hostChosen(params, 'catalog');
  if (none) return show(h('h1', null, 'Catalog'), h('p', { class: 'muted' }, 'No Host runs under dotnet levee dev, and the map is a running Host\'s.'));
  const m = await get(`/model${query({ host })}`);
  const vendors = m.roles.flatMap((r) => r.vendors.map((v) => ({ ...v, assembly: r.assembly })));
  show(
    h('h1', null, `Catalog of ${m.host.assembly}`), choose,
    h('h2', null, `Modules (${m.modules.length})`),
    h('div', { class: 'cards' }, m.modules.map((x) => h('div', { class: 'card' }, h('h3', null, x.name), h('div', { class: 'mono' }, x.assemblies.join(', ')), h('div', { class: 'muted' }, x.source)))),
    h('h2', null, `Operations (${m.operations.length})`),
    h('table', null,
      h('tr', null, ['name', 'access', 'effects', 'scope', 'policy', 'enqueues', 'writes', ''].map((t) => h('th', null, t))),
      m.operations.map((o) => h('tr', null,
        h('td', { class: 'mono', title: o.summary }, o.name, o.internal ? h('span', { class: 'muted' }, ' internal') : null),
        h('td', null, o.access), h('td', null, o.effects), h('td', null, o.scope),
        h('td', null, evidence(o.policy)), h('td', null, evidence(o.enqueues)), h('td', null, evidence(o.writes)),
        h('td', null, link(`#/traces${query({ operation: o.name })}`, 'calls named so'), o.internal ? null : [' · ', link(`#/playground${query({ host, operation: o.name })}`, 'try')])))),
    m.subscriptions.length ? [h('h2', null, `Subscriptions (${m.subscriptions.length})`), h('table', null, m.subscriptions.map((s) => h('tr', null,
      h('td', { class: 'mono' }, s.name), h('td', null, s.access), h('td', null, s.scope), h('td', { class: 'mono' }, s.item))))] : null,
    h('h2', null, `Ports (${m.ports.length})`),
    h('table', null, m.ports.map((p) => h('tr', null,
      h('td', { class: 'mono' }, p.port), h('td', null, p.adapters.map((a) => a.name ?? a.assembly).join(', ')),
      h('td', null, 'chosen: ', evidence(p.chosen)), h('td', { class: 'muted' }, p.selectedBy ?? '')))),
    h('h2', null, `Vendors (${vendors.length})`),
    h('table', null, vendors.map((v) => h('tr', null,
      h('td', { class: 'mono' }, v.provider), h('td', null, v.actions.map((a) => `${a.name} (${a.acts})`).join(', ')),
      h('td', null, 'in dev: ', evidence(v.devChoice, (c) => (c.because ? `${c.uses}, because ${c.because}` : c.uses)))))),
    h('h2', null, `Tables (${m.tables.length})`),
    h('table', null,
      h('tr', null, ['table', 'isolation', 'writers', 'migration'].map((t) => h('th', null, t))),
      m.tables.map((t) => h('tr', null,
        h('td', { class: 'mono' }, t.name),
        h('td', null, evidence(t.isolation, (i) => (i.column ? `${i.kind} by ${i.column}` : i.kind))),
        h('td', null, evidence(t.writers)),
        h('td', { class: 'muted' }, t.migration)))),
    h('h2', null, 'Clients'),
    h('table', null, m.clients.map((c) => h('tr', null, h('td', { class: 'mono' }, c.assembly), h('td', null, c.role), h('td', null, 'calls: ', evidence(c.calls))))),
    h('h2', null, 'Sign-in methods'),
    h('p', null, evidence(m.signInMethods)),
  );
}

let mermaidLoading = null;

function mermaid() {
  // Loaded only for a diagram: it's most of what the UI weighs.
  mermaidLoading ??= new Promise((resolve, reject) => {
    const script = h('script', { src: '/ui/mermaid.min.js' });
    script.onload = () => {
      // Labels as SVG text, never HTML, so its output parses as SVG alone.
      globalThis.mermaid.initialize({ startOnLoad: false, securityLevel: 'strict', htmlLabels: false, flowchart: { htmlLabels: false }, theme: matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'default' });
      resolve(globalThis.mermaid);
    };
    script.onerror = () => reject(new Error('Mermaid didn\'t load.'));
    document.head.append(script);
  });
  return mermaidLoading;
}

async function renderMermaid(source, into) {
  const m = await mermaid();
  const { svg } = await m.render(`diagram-${Date.now()}`, source);
  const parsed = new DOMParser().parseFromString(svg, 'image/svg+xml');
  if (parsed.getElementsByTagName('parsererror').length > 0) throw new Error('Mermaid drew something that isn\'t SVG.');
  into.replaceChildren(document.importNode(parsed.documentElement, true));
}

async function diagram(params) {
  const { host, choose, none } = await hostChosen(params, 'diagram');
  if (none) return show(h('h1', null, 'Diagram'), h('p', { class: 'muted' }, 'No Host runs under dotnet levee dev, and the diagram is a running Host\'s.'));
  const view = params.get('view') ?? 'modules';
  const source = await get(`/model${query({ host, format: 'mermaid', view })}`);
  const drawn = h('div', { class: 'diagram' }, h('p', { class: 'muted' }, 'Drawing…'));
  show(
    h('h1', null, 'Diagram'),
    h('div', { class: 'bar' }, choose,
      h('select', { onchange: (e) => { location.hash = `#/diagram${query({ host, view: e.target.value })}`; } },
        ['modules', 'roles', 'operations', 'data'].map((v) => h('option', { value: v, selected: v === view }, v)))),
    drawn,
    h('details', null, h('summary', null, 'Mermaid source'), h('pre', null, source)));
  try {
    await renderMermaid(source, drawn);
  } catch (e) {
    drawn.replaceChildren(refusal(e), h('pre', null, source));
  }
}

async function signin() {
  const [{ webs }, armed] = await Promise.all([run(), get('/signin/arm')]);
  show(
    h('h1', null, 'Sign in'),
    h('p', null, 'Opens a web\'s sign-in in this browser. Choose the scheme there; Levee\'s dev provider page then takes who signs in (an email, a subject, claims), and comes back through the scheme\'s real callback.'),
    armed ? h('div', { class: 'note' },
      `Armed by dotnet levee dev signin: the next sign-in${armed.arm.scheme ? ` with ${armed.arm.scheme}` : ''}${armed.arm.tenant ? ` of ${armed.arm.tenant}` : ''} is ${armed.arm.as}, without the page, until ${when(armed.expires)}. `,
      h('button', { onclick: async () => { try { await change('DELETE', '/signin/arm'); } catch (e) { if (!(e instanceof Refusal && e.status === 404)) throw e; } route(); } }, 'Disarm')) : null,
    webs.length === 0 ? h('p', { class: 'muted' }, 'No web runs under dotnet levee dev yet.') : h('table', null, webs.map((w) => {
      const path = h('input', { value: '/sign-in', size: 24, 'aria-label': `${w.name}'s sign-in path` });
      const said = h('span');
      return h('tr', null,
        h('td', null, w.name), h('td', { class: 'mono' }, w.url),
        h('td', null, path, ' ', h('button', { class: 'primary', onclick: () => {
          const p = path.value.trim();
          if (!p.startsWith('/') || p.startsWith('//')) {
            said.replaceChildren(refusal(`${p} isn't a path of the web's: /<your-sign-in-path>.`));
            return;
          }
          window.open(new URL(p, w.url).toString(), '_blank', 'noopener,noreferrer');
        } }, 'Sign in'), said));
    })),
    h('p', { class: 'muted' }, 'A browser signed in already goes straight back as whoever it is: sign out first.'));
}

async function playground(params) {
  const { callable } = await run();
  if (callable.length === 0) {
    return show(h('h1', null, 'Playground'), h('p', { class: 'muted' }, 'No Host dotnet levee dev runs in Development listens, so there are no operations to call.'));
  }
  const host = callable.find((x) => x.name === params.get('host')) ?? callable[0];
  const identity = host.signsIn;
  // Left empty, the Host says where it maps its operations; one mapped where it can't say (in a group) is named once, and kept.
  const pathKey = `levee.playground.path.${host.name}`;
  const path = h('input', { class: 'mono', size: 16, value: localStorage.getItem(pathKey) ?? '', placeholder: 'where it says', 'aria-label': `where ${host.name} answers its operations` });
  path.addEventListener('change', () => localStorage.setItem(pathKey, path.value.trim()));
  const operation = h('input', { class: 'mono', size: 40, placeholder: 'notes.create', value: params.get('operation') ?? '', list: 'operations' });
  const options = h('datalist', { id: 'operations' });
  const input = h('textarea', { placeholder: '{ }', spellcheck: 'false' });
  const claims = h('div', { class: 'claims' });
  const token = h('input', { type: 'password', size: 60, autocomplete: 'off', placeholder: `an access token ${host.name} issued` });
  const answer = h('div');
  const schema = h('div');
  let listed = [];

  const claim = (named = 'claim') => {
    const row = [h('input', { placeholder: named }), h('input', { placeholder: 'value' }), h('button', { type: 'button', onclick: () => row.forEach((e) => e.remove()) }, '×')];
    append(claims, row);
  };
  // Empty, sub only suggested: a row left as it starts is no claim, so the call goes as anyone rather than as half a claim.
  if (!identity) claim('sub');

  const credential = () => {
    if (identity || token.value.trim()) return { token: token.value };
    const inputs = [...claims.querySelectorAll('input')];
    const pairs = [];
    for (let i = 0; i + 1 < inputs.length; i += 2) pairs.push({ name: inputs[i].value.trim(), value: inputs[i + 1].value });
    return { claims: pairs.filter((c) => c.name || c.value) };
  };

  const call = async (withOperation) => {
    answer.replaceChildren(h('p', { class: 'muted' }, 'Sending…'));
    const raw = withOperation ? input.value.trim() : '';
    if (raw) {
      try {
        JSON.parse(raw);
      } catch (e) {
        answer.replaceChildren(refusal(`The input isn't JSON: ${e.message}`));
        return;
      }
    }
    const asked = JSON.stringify({ host: host.name, path: path.value.trim(), ...(withOperation ? { operation: operation.value.trim() } : {}), ...credential() });
    // The input goes as it's written, never through a JS number: an id past 2^53 would come out another one.
    const body = raw ? `${asked.slice(0, -1)},"input":${raw}}` : asked;
    try {
      const a = await changeText('POST', '/playground', body);
      if (!path.value.trim()) path.placeholder = a.path;
      let shown = a.body;
      let json = null;
      try {
        json = JSON.parse(a.body);
        shown = indented(a.body);
      } catch {
        // Not JSON: shown as the Host sent it.
      }
      if (!withOperation && a.status === 200 && Array.isArray(json)) {
        listed = json;
        options.replaceChildren(...json.map((o) => h('option', { value: o.name }, o.summary ?? '')));
      }
      answer.replaceChildren(
        h('p', null, `${a.host} answered at ${a.path} `, h('span', { class: `status ${a.status < 400 ? 'ok' : 'failed'}` }, String(a.status)),
          a.truncated ? h('span', { class: 'muted' }, ' (cut at 1 MiB)') : null,
          a.operation ? [' · ', link(`#/traces${query({ operation: a.operation })}`, 'calls named so')] : null),
        h('pre', null, shown));
    } catch (e) {
      answer.replaceChildren(refusal(e));
    }
  };

  const describe = () => {
    const o = listed.find((x) => x.name === operation.value.trim());
    schema.replaceChildren(o ? append(h('details', null), [h('summary', null, `${o.name}'s input schema`), h('pre', null, JSON.stringify(o.input, null, 2))]) : '');
  };
  operation.addEventListener('change', describe);

  show(
    h('h1', null, 'Playground'),
    h('p', null, `Runs an operation on ${host.name} through its own operations' route: its authentication, its principal, its access policy, as a client of it would.`),
    h('div', { class: 'bar' },
      callable.length > 1 ? h('label', null, 'Host', h('select', { onchange: (e) => { location.hash = `#/playground${query({ host: e.target.value })}`; } },
        callable.map((x) => h('option', { value: x.name, selected: x.name === host.name }, x.name)))) : h('span', null, 'Host ', h('strong', null, host.name)),
      h('span', { class: 'muted mono' }, host.url), h('label', null, 'Operations at ', path)),
    h('h2', null, 'As'),
    identity
      ? h('p', null, `${host.name} signs people in with Levee.Identity, which takes its own tokens alone: paste one it issued (a device sign-in), or none to call as anyone. `, token)
      : [claims, h('div', { class: 'bar' }, h('button', { type: 'button', onclick: () => claim() }, 'Add a claim'),
        h('span', { class: 'muted' }, 'The claims make a Development token, the first naming who, which a Host reads where it registers AddLeveeDevelopment(). Or a token its own authentication takes (an API key); or neither, to call as anyone: '), token)],
    h('h2', null, 'Call'),
    h('div', { class: 'bar' }, operation, options, h('button', { type: 'button', onclick: () => call(false) }, 'List what this caller may run')),
    schema,
    input,
    h('div', { class: 'bar' }, h('button', { class: 'primary', type: 'button', onclick: () => call(true) }, 'Run')),
    answer);
}

function settings() {
  const field = h('input', { size: 70, value: localStorage.getItem(viewerKey) ?? defaultViewer, class: 'mono' });
  const said = h('div');
  show(
    h('h1', null, 'Settings'),
    h('h2', null, 'Trace viewer'),
    h('p', null, 'Where a call\'s trace id links out to: the app\'s Aspire dashboard or OpenTelemetry UI, with {traceId} where the id goes. Kept in this browser only.'),
    h('div', { class: 'bar' }, field,
      h('button', { onclick: () => {
        const v = field.value.trim();
        if (!validViewer(v)) {
          said.replaceChildren(refusal('An http or https URL with {traceId} in it: http://localhost:18888/traces/detail/{traceId}.'));
          return;
        }
        localStorage.setItem(viewerKey, v);
        said.replaceChildren(h('p', { class: 'muted' }, 'Kept.'));
      } }, 'Keep'),
      h('button', { onclick: () => { localStorage.removeItem(viewerKey); route(); } }, 'Aspire\'s default')),
    said);
}

// ---- Routing: #/section[/id][?query]

// The same hash again is a refresh, which hashchange never fires for.
function go(hash) {
  if (location.hash === hash) route();
  else location.hash = hash;
}

async function route() {
  routing?.abort();
  routing = new AbortController();
  const { signal } = routing;
  const [path, search] = (location.hash.slice(1) || '/traces').split('?');
  const [, section, id] = path.split('/');
  const params = new URLSearchParams(search ?? '');
  for (const a of nav.children) a.classList.toggle('current', a.dataset.section === section);
  try {
    switch (section) {
      case 'traces': return await (id ? trace(decodeURIComponent(id)) : traces(params));
      case 'inbox': return await (id ? send(decodeURIComponent(id)) : inbox(params));
      case 'jobs': return await (id && /^\d+$/.test(id) ? job(id) : jobs(params));
      case 'catalog': return await catalog(params);
      case 'diagram': return await diagram(params);
      case 'signin': return await signin();
      case 'playground': return await playground(params);
      case 'settings': return settings();
      default: location.hash = '#/traces';
    }
  } catch (e) {
    if (!signal.aborted) show(refusal(e));
  }
}

for (const [section, title] of sections) {
  const a = h('a', { href: `#/${section}` }, title);
  a.dataset.section = section;
  nav.append(a);
}
addEventListener('hashchange', route);
session().catch(() => {});
route();
