import { declareOwned } from './owned.ts';
import { watched } from './watch.ts';

/**
 * A web's script: a light-DOM custom element around markup the server rendered, which it enhances and never renders. Each
 * connection has one AbortController: every listener, timer and observer made through it ends when the element leaves the
 * page, however it leaves (a swap, a history restore, a morph that replaces it), so nothing it set up outlives it. A move
 * within the page isn't leaving it, where the browser can tell (moveBefore, which a morph uses).
 */
export abstract class LeveeElement extends HTMLElement {
  /**
   * What the element, or a library it hosts, owns, which a morph leaves as the browser has it: `'children'` (a chart's
   * canvas, a picker's popup), or the attributes it sets (`'hidden aria-expanded'`), as `data-client-owned` names them. It's
   * written into the element's `data-client-owned` as it connects.
   */
  static readonly owns: string = '';

  #connection: AbortController | null = null;

  /** This connection's signal: aborted as the element leaves the page. */
  protected get signal(): AbortSignal {
    if (this.#connection === null) throw new Error(`<${this.localName}> isn't connected: its signal is its connection's.`);
    return this.#connection.signal;
  }

  connectedCallback(): void {
    this.#connection?.abort();
    const connection = new AbortController();
    this.#connection = connection;
    declareOwned(this);
    if (import.meta.env.DEV) watched(this, () => this.connected(connection.signal));
    else this.connected(connection.signal);
  }

  disconnectedCallback(): void {
    this.#connection?.abort();
    this.#connection = null;
  }

  /**
   * Moved within the page by moveBefore (a morph reordering what it matched), where the browser has it: the element never
   * left, so its connection, and what a library built in it, are kept. Where it doesn't, a move is a disconnect and a
   * connect: the connection ends and `connected` runs again.
   */
  connectedMoveCallback(): void {}

  /** What the element does while it's on the page; everything it sets up takes `signal`, or goes through the helpers below. */
  protected abstract connected(signal: AbortSignal): void;

  /** A listener that ends with this connection, on the element, the document, the window or anything else. */
  protected on<K extends keyof WindowEventMap>(target: Window, type: K, listener: (event: WindowEventMap[K]) => void, options?: Listening): void;
  protected on<K extends keyof DocumentEventMap>(target: Document, type: K, listener: (event: DocumentEventMap[K]) => void, options?: Listening): void;
  protected on<K extends keyof HTMLElementEventMap>(target: HTMLElement, type: K, listener: (event: HTMLElementEventMap[K]) => void, options?: Listening): void;
  protected on(target: EventTarget, type: string, listener: (event: Event) => void, options?: Listening): void;
  protected on(target: EventTarget, type: string, listener: (event: Event) => void, options?: Listening): void {
    target.addEventListener(type, listener, { ...options, signal: this.signal });
  }

  /** `run` every `ms` milliseconds until the connection ends. */
  protected every(ms: number, run: () => void): void {
    const timer = window.setInterval(run, ms);
    this.signal.addEventListener('abort', () => window.clearInterval(timer), { once: true });
  }

  /** `run` once after `ms` milliseconds, unless the connection ends first. */
  protected later(ms: number, run: () => void): void {
    const timer = window.setTimeout(run, ms);
    this.signal.addEventListener('abort', () => window.clearTimeout(timer), { once: true });
  }

  /** An observer (mutation, resize, intersection) disconnected when the connection ends. */
  protected observe<T extends { disconnect(): void }>(observer: T): T {
    this.signal.addEventListener('abort', () => observer.disconnect(), { once: true });
    return observer;
  }
}

/** A listener's options; its signal is always the connection's. */
export type Listening = Omit<AddEventListenerOptions, 'signal'>;
