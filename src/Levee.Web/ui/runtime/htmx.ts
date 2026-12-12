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
  refreshRegions();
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

/** The page's token, on every request htmx sends that isn't a GET; replaced when a sign-in mid-page rotates it. */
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
    const token = (event as CustomEvent<{ token?: string }>).detail?.token;
    const held = meta();
    if (held !== null && typeof token === 'string') held.content = token;
  });
}

/**
 * A stream htmx opens anew (its EventSource closed, as on a failure to open), not the browser reopening one, which sends
 * `Last-Event-ID`: the URL says so, so the server brings the page up to date with what it missed rather than skip the
 * subscription's opening read, as it does for a page just rendered.
 */
export function reopenedStreams(): (url: string) => EventSource {
  const opened = new Set<string>();
  return (url) => {
    const again = opened.has(url);
    opened.add(url);
    const at = new URL(url, document.baseURI);
    if (again) at.searchParams.set('levee-reopened', '1');
    return new EventSource(at.pathname + at.search, { withCredentials: true });
  };
}

/** The session ended: to the web's sign-in, which comes back to this page once signed in again. */
function signInAgain(source: EventSource, path: string): void {
  const to = new URL(path, document.baseURI);
  if (to.origin !== location.origin) return;
  source.close();
  to.searchParams.set('returnUrl', location.pathname + location.search);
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
function followLive(): void {
  (htmx as unknown as { createEventSource: (url: string) => EventSource }).createEventSource = reopenedStreams();
  const followed = new WeakSet<EventSource>();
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
  if (import.meta.env.DEV) {
    document.addEventListener('DOMContentLoaded', () => {
      const streams = document.querySelectorAll('[sse-connect]').length;
      if (streams > 1) loud(`This page opens ${streams} live streams (sse-connect); a page follows one, which every live element shares.`);
    });
  }
}
