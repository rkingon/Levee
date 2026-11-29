/// <reference types="vite/client" />
import type { HtmxBeforeSwapDetails, HtmxResponseInfo } from 'htmx.org';
import { configureHtmx } from './htmx.ts';
import { startLoader } from './loader.ts';

/**
 * Levee's web runtime, as `levee` (the alias levee() sets): the web's `src/main.ts` imports it once, its elements import
 * `LeveeElement` from it. Importing it configures htmx and starts the loader; nothing else runs at a module's top level.
 */
export { LeveeElement, type Listening } from './element.ts';
export { default as htmx } from 'htmx.org';

configureHtmx();
startLoader();

/** A problem as Levee answers one (application/problem+json), read by a failure's element. */
export interface Problem {
  readonly title?: string;
  readonly status?: number;
  readonly detail?: string;
  readonly code?: string;
  readonly trace?: string;
}

/** What the server says to the page through HX-Trigger (HtmxResponseExtensions), and htmx's own events, typed. */
interface LeveeEvents {
  'levee:toast': CustomEvent<{ message: string; kind: string }>;
  'levee:antiforgery': CustomEvent<{ token: string }>;
  'levee:failed': CustomEvent<Problem | null>;
  'htmx:configRequest': CustomEvent<{ verb: string; headers: Record<string, string>; elt: Element }>;
  'htmx:beforeSwap': CustomEvent<HtmxBeforeSwapDetails & { elt: Element }>;
  'htmx:afterSwap': CustomEvent<HtmxResponseInfo & { elt: Element }>;
  'htmx:afterSettle': CustomEvent<HtmxResponseInfo & { elt: Element }>;
  'htmx:responseError': CustomEvent<HtmxResponseInfo & { elt: Element }>;
  'htmx:sendError': CustomEvent<HtmxResponseInfo & { elt: Element }>;
  'htmx:timeout': CustomEvent<HtmxResponseInfo & { elt: Element }>;
  'htmx:sseError': CustomEvent<{ error: Event; source: EventSource }>;
}

declare global {
  // eslint-disable-next-line @typescript-eslint/no-empty-object-type
  interface DocumentEventMap extends LeveeEvents {}
  // eslint-disable-next-line @typescript-eslint/no-empty-object-type
  interface HTMLElementEventMap extends LeveeEvents {}
}
