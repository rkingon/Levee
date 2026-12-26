import htmx from 'htmx.org';
import 'htmx-ext-sse';
import { defineMorph, holdMorphs, loud } from './morph.ts';
import { followViewTransitions } from './transitions.ts';

/** htmx, configured once for every Levee web: the server renders, htmx swaps, and nothing a response carries runs as code. */
export function configureHtmx(): void {
  htmx.config.allowEval = false;
  htmx.config.allowScriptTags = false;
  htmx.config.responseHandling = [
    { code: '204', swap: false },
    { code: '[23]..', swap: true },
    // A form refused (LeveeResults.Invalid) comes back as the form again, swapped where it is.
    { code: '422', swap: true, error: false },
    { code: '[45]..', swap: false, error: true },
  ];
  // Back and forward ask the server, as a page load: it holds what's true now, and a snapshot's token can predate a sign-in.
  htmx.config.historyCacheSize = 0;
  htmx.config.refreshOnHistoryMiss = true;
  // An element's hx-* is bound as it's swapped in, not a tick later, so what's typed straight away isn't missed.
  htmx.config.defaultSettleDelay = 0;
  // What an element does is on the element: no hx-target or hx-swap inherited from a container it happens to sit in.
  htmx.config.disableInheritance = true;
  followViewTransitions();
  defineMorph();
  holdMorphs();
  sendAntiforgery();
  followLive();
  followSignInPage();
  keepPlace();
  refreshRegions();
}

/** A link that keeps the reader's place (`<HxLink>`). */
const keepsPlace = '[data-levee-keeps-place]';

/**
 * The window held where the reader was through a navigation that keeps their place: the page it brings may be shorter until
 * its regions have fetched (a placeholder where the content was), and a browser clamps the scroll to a shorter page and
 * never gives it back. So the document keeps the height it had until every request the new page sends has ended, then
 * takes its own.
 */
function keepPlace(): void {
  let held = false;
  let settled = false;
  let sent = 0;
  let at = 0;
  let longest: ReturnType<typeof setTimeout> | undefined;
  const root = document.documentElement;
  const height = (): number => Math.max(root.scrollHeight, root.offsetHeight, document.body?.scrollHeight ?? 0);
  // Clamped anyway (a browser that measured the page before the height held): back where the reader was, where the page
  // now reaches it.
  const restore = (): void => {
    if (window.scrollY < at && at <= height() - window.innerHeight) window.scrollTo(window.scrollX, at);
  };
  const release = (): void => {
    if (!held || !settled || sent > 0) return;
    held = false;
    clearTimeout(longest);
    root.style.minHeight = '';
    restore();
  };
  // The element that asked: a swap's and a settle's own element is the body they went into.
  const asker = (event: Event): unknown => {
    const { elt, requestConfig } = (event as CustomEvent<{ elt?: unknown; requestConfig?: { elt?: unknown } }>).detail ?? {};
    return requestConfig?.elt ?? elt;
  };
  const placed = (event: Event): boolean => {
    const asked = asker(event);
    return asked instanceof Element && asked.matches(keepsPlace);
  };
  // One page at a time, the last clicked shown: an earlier link's answer arriving after is never swapped in, and nothing is
  // aborted, which htmx would log as a failure.
  let latest: unknown;
  document.addEventListener('htmx:beforeRequest', (event) => {
    if (placed(event)) latest = asker(event);
  });
  document.addEventListener('htmx:beforeSwap', (event) => {
    if (!placed(event)) return;
    if (asker(event) !== latest) {
      (event as CustomEvent<{ shouldSwap: boolean }>).detail.shouldSwap = false;
      return;
    }
    at = window.scrollY;
    root.style.minHeight = `${height()}px`;
    [held, settled, sent] = [true, false, 0];
    clearTimeout(longest);
    // However the new page's requests go, it's held no longer than this.
    longest = setTimeout(() => {
      [settled, sent] = [true, 0];
      release();
    }, 10_000);
  });
  // The page's own regions ask once it's swapped in, a view transition's update after the navigation's request has ended.
  document.addEventListener('htmx:beforeRequest', (event) => {
    if (held && !placed(event)) sent++;
  });
  const answered = (): void => {
    sent = Math.max(0, sent - 1);
    setTimeout(release, 0);
  };
  // A region's answer is in once it has settled, a view transition's update after its request has ended; one that swaps
  // nothing (a 204, a failure the page shows elsewhere) is in as its request ends.
  document.addEventListener('htmx:afterRequest', (event) => {
    if (!held || placed(event)) return;
    const status = (event as CustomEvent<{ xhr?: XMLHttpRequest }>).detail.xhr?.status ?? 0;
    if (status === 204 || status === 0 || (status >= 400 && status !== 422)) answered();
  });
  document.addEventListener('htmx:afterSettle', (event) => {
    if (!held) return;
    if (!placed(event)) {
      answered();
      return;
    }
    settled = true;
    // Its regions' load triggers fire as it's processed: released after them, or now where it sends nothing.
    setTimeout(release, 0);
  });
}

const regions = '[data-levee-region]';

/** Whether a region fetches itself again on `levee:refresh`: every one but a pushed one, which its stream keeps. */
const refreshes = (region: Element): boolean => /(^|[\s,])levee:refresh(\s|,|$)/.test(region.getAttribute('hx-trigger') ?? '');

/**
 * A region refreshed on purpose: a write's answer names the regions it changed (`RefreshRegion`), each refreshed wherever
 * the page shows it. And a region whose requests overlapped a write into it (a refresh in flight as a button posts, two
 * buttons' answers) is refreshed once more after the last write ends: answers land in any order, and one asked for after
 * every write is at least as new as all of them.
 */
function refreshRegions(): void {
  document.addEventListener('levee/refresh-regions', (event) => {
    const urls = (event as CustomEvent<{ urls?: unknown }>).detail?.urls;
    if (!Array.isArray(urls)) return;
    for (const region of document.querySelectorAll(regions)) {
      if (refreshes(region) && urls.includes(region.getAttribute('hx-get'))) htmx.trigger(region, 'levee:refresh');
    }
  });
  const held = new WeakMap<Element, { reads: number; writes: number; overlapped: boolean }>();
  // At send, which nothing cancels after, so every request counted ends. A view transition's update runs in the order
  // it started, so a swap scheduled before the refresh is sent lands before the refresh's.
  document.addEventListener('htmx:beforeSend', (event) => {
    const { elt, target, xhr, requestConfig } = (event as CustomEvent<RequestDetail>).detail;
    if (!target.matches(regions) || !refreshes(target)) return;
    const read = requestConfig.verb === 'get';
    if (read && elt !== target) return;
    let region = held.get(target);
    if (region === undefined) held.set(target, (region = { reads: 0, writes: 0, overlapped: false }));
    if (region.writes > 0 || (!read && region.reads > 0)) region.overlapped = true;
    if (read) region.reads++;
    else region.writes++;
    // The request's own end, which a requester removed from the page as it waited still reaches.
    xhr.addEventListener('loadend', () => {
      if (read) {
        region.reads--;
        return;
      }
      region.writes--;
      if (region.writes > 0 || !region.overlapped) return;
      region.overlapped = false;
      if (target.isConnected) htmx.trigger(target, 'levee:refresh');
    });
  });
}

interface RequestDetail {
  readonly elt: Element;
  readonly target: Element;
  readonly xhr: XMLHttpRequest;
  readonly requestConfig: { readonly verb: string };
}

/**
 * The page's token, on every request htmx sends that isn't a GET; replaced when a sign-in mid-page rotates it, in the meta and in
 * the hidden field of every form whose every submission posts to this web, since a plain form posts its field, never htmx's
 * header. A form that can submit elsewhere, or by GET, keeps its own: the token never leaves this web or lands in a URL.
 */
function sendAntiforgery(): void {
  const meta = (): HTMLMetaElement | null => document.querySelector<HTMLMetaElement>('meta[name="levee-antiforgery"]');
  document.addEventListener('htmx:configRequest', (event) => {
    const detail = (event as CustomEvent<{ verb: string; headers: Record<string, string> }>).detail;
    const token = meta();
    const header = token?.dataset['header'];
    if (detail.verb === 'get' || token === null || header === undefined || token.content.length === 0) return;
    detail.headers[header] = token.content;
  });
  document.addEventListener('levee:antiforgery', (event) => {
    const detail = (event as CustomEvent<{ token?: string; field?: string }>).detail;
    const token = detail?.token;
    const held = meta();
    if (typeof token !== 'string' || held === null) return;
    held.content = token;
    const field = detail?.field;
    const base = held.dataset['base'];
    if (typeof field !== 'string' || base === undefined) return;
    const posts = new Map<HTMLFormElement, boolean>();
    // By owner, not ancestry: a field or button outside its form (`form=`) is the form's all the same.
    for (const input of document.querySelectorAll<HTMLInputElement>('input[type="hidden"]')) {
      const form = input.form;
      if (input.name !== field || form === null) continue;
      if (!posts.has(form)) posts.set(form, postsHere(form, base));
      if (posts.get(form)) input.value = token;
    }
  });
}

/** Whether every submission `form` can make (its own, and each submitter's overrides) is a POST to this web, beneath `base`. */
function postsHere(form: HTMLFormElement, base: string): boolean {
  // The form's own action and method, never a control named `action` or `method` that shadows them.
  const own = (name: 'action' | 'method'): string => Object.getOwnPropertyDescriptor(HTMLFormElement.prototype, name)!.get!.call(form) as string;
  const within = unreserved(base);
  const here = (url: string): boolean => {
    try {
      const to = new URL(url, document.baseURI);
      const path = unreserved(to.pathname);
      return to.origin === location.origin && (path.startsWith(within) || path === within.replace(/\/$/, ''));
    } catch {
      return false;
    }
  };
  const submissions = [{ action: own('action'), method: own('method') }];
  // By owner, not ancestry or `elements` (which leaves out an image button): one outside the form (`form=`) submits it too.
  for (const control of document.querySelectorAll<HTMLButtonElement | HTMLInputElement>('button, input[type="submit"], input[type="image"]')) {
    if (control.form !== form || !(control.type === 'submit' || control.type === 'image')) continue;
    submissions.push({
      action: control.hasAttribute('formaction') ? control.formAction : own('action'),
      method: control.hasAttribute('formmethod') ? control.formMethod : own('method'),
    });
  }
  return submissions.every((submission) => submission.method.toLowerCase() === 'post' && here(submission.action));
}

/** A path with its percent-encoded unreserved characters decoded (RFC 3986 2.3), so two spellings of one path compare alike. */
function unreserved(path: string): string {
  return path.replace(/%([0-9A-Fa-f]{2})/g, (escaped, hex: string) => {
    const character = String.fromCharCode(parseInt(hex, 16));
    return /[A-Za-z0-9\-._~]/.test(character) ? character : escaped.toUpperCase();
  });
}

/** The position each live stream's URL last read from a run, sent back as its stream is opened anew (`levee-after`). */
const positions = new Map<string, string>();

/** The id a stream holding no position sends: reopened, from nowhere. */
const noPosition = 'levee';

/**
 * A stream htmx opens anew (its EventSource closed, as on a failure to open), not the browser reopening one, which sends
 * `Last-Event-ID`: the URL says so, so the server brings the page up to date with what it missed rather than skip the
 * subscription's opening read, as it does for a page just rendered, and carries the position it last read, so a resumable
 * one goes on from there. Every one says the runtime reads a resumable stream's runs (`levee-resumes`).
 */
/** The live streams' URLs opened on this page, so opening one again says so; one whose element went opens anew. */
const opened = new Set<string>();

export function reopenedStreams(): (url: string) => EventSource {
  return (url) => {
    const again = opened.has(url);
    opened.add(url);
    const at = new URL(url, document.baseURI);
    at.searchParams.set('levee-resumes', '1');
    if (again) {
      at.searchParams.set('levee-reopened', '1');
      const position = positions.get(url);
      if (position !== undefined) at.searchParams.set('levee-after', position);
    }
    const source = new EventSource(at.pathname + at.search, { withCredentials: true });
    sources.set(source, url);
    return source;
  };
}

/** The URL each stream was opened for, as the page names it: what its position is kept by. */
const sources = new WeakMap<EventSource, string>();

/**
 * A resumable stream's run: its events, in order, dispatched on the stream as if each had come alone, so the elements
 * following them swap as ever; the browser received all of them or none. Its id is the position past them.
 */
function readRun(source: EventSource, message: MessageEvent<string>): void {
  const url = sources.get(source);
  if (url !== undefined) {
    if (message.lastEventId === '' || message.lastEventId === noPosition) positions.delete(url);
    else positions.set(url, message.lastEventId);
  }
  let events: unknown;
  try {
    events = JSON.parse(message.data);
  } catch {
    return;
  }
  if (!Array.isArray(events)) return;
  for (const each of events as { event?: unknown; data?: unknown }[]) {
    if (typeof each?.event !== 'string' || typeof each.data !== 'string') continue;
    source.dispatchEvent(new MessageEvent(each.event, { data: each.data, lastEventId: message.lastEventId }));
  }
}

/**
 * A path as the server matches it: unescaped as its path is, every escape but `%2F`; then ordinal, ignoring case, each
 * character cased alone, by its upper case where that's one character, else its lower (`ᾈ` is `ᾀ`'s); `ı` and `ſ` kept, as
 * .NET's ordinal casing keeps them.
 */
function folded(path: string): string {
  let unescaped = path;
  try {
    unescaped = path.split(/%2F/i).map(decodeURIComponent).join('%2F');
  } catch {
    // Malformed escapes: compared as they're written.
  }
  return Array.from(unescaped, (c) => {
    if (c === '\u0131' || c === '\u017f') return c;
    const upper = c.toUpperCase();
    if (upper.length === c.length) return upper;
    const lower = c.toLowerCase();
    return lower.length === c.length ? lower : c;
  }).join('');
}

/** Whether two paths reach the same page as the server matches them. */
const samePath = (a: string, b: string): boolean => folded(a) === folded(b);

const signInPageNamed = 'meta[name="levee-sign-in-again"]';

/** A whole document's start, past any comments before it; a comment can't run on past its first close. */
const wholeDocument = /^\s*(?:<!--(?:(?!-->)[\s\S])*-->\s*)*(?:<!doctype\s|<html[\s>])/i;

/**
 * A boosted navigation swaps the body and keeps the head: as it commits (its address pushed or replaced), the head names the
 * app's sign-in page as the page it brings does, or names none, never as the page it left did. A response that isn't a whole
 * document (a fragment) leaves it. Only what the runtime reads is copied: the response's element itself never enters the page.
 */
function followSignInPage(): void {
  document.addEventListener('htmx:beforeHistoryUpdate', (event) => {
    const detail = (event as CustomEvent<{ boosted?: boolean; xhr?: XMLHttpRequest }>).detail;
    const response: unknown = detail.xhr?.response;
    if (!detail.boosted || typeof response !== 'string' || !wholeDocument.test(response)) return;
    const brought = new DOMParser().parseFromString(response, 'text/html').head.querySelector<HTMLMetaElement>(signInPageNamed);
    document.head.querySelectorAll(signInPageNamed).forEach((named) => named.remove());
    if (!brought) return;
    const named = document.createElement('meta');
    named.name = 'levee-sign-in-again';
    named.content = brought.content;
    const base = brought.dataset['base'];
    if (base !== undefined) named.dataset['base'] = base;
    document.head.append(named);
  });
}

/**
 * Whether this page is the sign-in page `to` already: its own path, or, on the app's own page or a step beneath it, which
 * the server names in the head, that page's, the mount compared as the proxy forwarded it, by case, the route beneath it
 * as the server matches it.
 */
function onSignInPage(to: string): boolean {
  const named = document.querySelector<HTMLMetaElement>(signInPageNamed);
  if (named?.content) {
    const mount = new URL(named.dataset['base'] ?? '/', document.baseURI).pathname.replace(/\/$/, '');
    const route = (path: string): string | null => (path.startsWith(`${mount}/`) ? path.slice(mount.length) : null);
    const [sent, appsPage] = [route(to), route(new URL(named.content, document.baseURI).pathname)];
    if (sent !== null && appsPage !== null && samePath(sent, appsPage)) return true;
  }
  return samePath(to, location.pathname);
}

/** The session ended: to the web's sign-in, which comes back to this page once signed in again. */
function signInAgain(source: EventSource, path: string): void {
  const to = new URL(path, document.baseURI);
  if (to.origin !== location.origin) return;
  source.close();
  // Going there again would lose where it goes back to.
  if (onSignInPage(to.pathname)) return;
  // A path that reads as another host's (`//host/…`) goes back nowhere: the sign-in falls back to the web's root.
  if (!location.pathname.startsWith('//')) to.searchParams.set('returnUrl', location.pathname + location.search);
  location.assign(to.href);
}

/**
 * A live page's stream: one per page. Asked who the browser is signed in as now (`levee:recheck`), it answers with its
 * cookies, at the URL the server sent. Ended for good (`levee:closed`), it's closed rather than opened again: the browser's
 * caller changed since the page opened (signed out, or someone else), and the page loads again as whoever it is; or the
 * caller lost access, and the failure is shown by the layout's `<levee-failure>`. Its session ended (`levee:sign-in`, or a
 * recheck answered so), the browser signs in again and comes back to the page, as the page's own request would. Its
 * subscription done (`levee/completed`), it's closed with nothing to say. Ended otherwise, the browser opens it again and
 * the page reads it whole.
 */
/** The streams followed already: configured again (a test's each time), a stream is still followed once. */
const followed = new WeakSet<EventSource>();

function followLive(): void {
  (htmx as unknown as { createEventSource: (url: string) => EventSource }).createEventSource = reopenedStreams();
  document.addEventListener('htmx:sseOpen', (event) => {
    const source = (event as CustomEvent<{ source: EventSource }>).detail.source;
    const element = event.target;
    if (followed.has(source)) return;
    followed.add(source);
    source.addEventListener('levee:recheck', (message) => {
      const asked = new URL((message as MessageEvent<string>).data, document.baseURI);
      if (asked.origin !== location.origin) return;
      void fetch(asked, { credentials: 'same-origin', cache: 'no-store' })
        .then((answer) => {
          const signIn = answer.status === 401 ? answer.headers.get('Levee-Sign-In') : null;
          if (signIn !== null) signInAgain(source, signIn);
        })
        .catch(() => undefined);
    });
    source.addEventListener('levee:sign-in', (message) => signInAgain(source, (message as MessageEvent<string>).data));
    source.addEventListener('levee/completed', () => source.close());
    source.addEventListener('levee/run', (message) => readRun(source, message as MessageEvent<string>));
    // What the page shows can't be brought forward: it loads again, as whoever is signed in, and its stream with it.
    source.addEventListener('levee/reset', () => {
      source.close();
      const url = sources.get(source);
      if (url !== undefined) positions.delete(url);
      location.reload();
    });
    source.addEventListener('levee:closed', (message) => {
      source.close();
      let problem: unknown = null;
      try {
        problem = JSON.parse((message as MessageEvent<string>).data);
      } catch {
        problem = null;
      }
      if ((problem as { code?: unknown } | null)?.code === 'live.caller_changed') {
        location.reload();
        return;
      }
      (element instanceof Element ? element : document).dispatchEvent(new CustomEvent('levee:failed', { bubbles: true, detail: problem }));
    });
  });
  // A live element taken off the page takes its stream's position with it: one mounted later at that URL starts afresh.
  document.addEventListener('htmx:beforeCleanupElement', (event) => {
    const url = (event.target as Element | null)?.getAttribute?.('sse-connect');
    if (!url) return;
    positions.delete(url);
    opened.delete(url);
  });
  if (import.meta.env.DEV) {
    document.addEventListener('DOMContentLoaded', () => {
      const streams = document.querySelectorAll('[sse-connect]').length;
      if (streams > 1) loud(`This page opens ${streams} live streams (sse-connect); a page follows one, which every live element shares.`);
    });
  }
}
