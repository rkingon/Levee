import htmx from 'htmx.org';

/**
 * Every swap (a morph, a boosted navigation, a fragment) as a view transition where the browser has them, so what changes
 * cross-fades rather than jumps; never for a reader who asked for less motion, nor in a web that turned them off
 * (`LeveeWebOptions.ViewTransitions`, which `<ViteAssets />` writes as a meta tag). One swap opts out with `transition:false`
 * in its `hx-swap`. A navigation between pages is `<ViteAssets />`'s, whose `@view-transition` opt-in is the head's first rule.
 */
export function followViewTransitions(): void {
  htmx.config.globalViewTransitions = document.querySelector('meta[name="levee-view-transitions"]')?.getAttribute('content') !== 'off';
  const reduced = window.matchMedia('(prefers-reduced-motion: reduce)');
  document.addEventListener('htmx:beforeTransition', (event) => {
    if (reduced.matches) event.preventDefault();
  });
  quietSkips(document);
}

/** A transition skipped: a newer one, a navigation, or the page hidden ended it first. Its swap still ran. */
export const skipped = (reason: unknown): boolean => reason instanceof DOMException && (reason.name === 'AbortError' || reason.name === 'InvalidStateError');

type Starts = Pick<Document, 'startViewTransition'>;

const quieted = new WeakSet<Starts>();

/**
 * htmx starts a transition and drops it, so a skipped one's promises reject with nothing to hear them: the page reports an
 * unhandled rejection for what's only an animation cut short. A skip is heard and dropped; anything else (the swap itself
 * failing, in its update callback) still reaches the page, once.
 */
export function quietSkips(doc: Starts): void {
  const start = doc.startViewTransition;
  if (typeof start !== 'function' || quieted.has(doc)) return;
  quieted.add(doc);
  doc.startViewTransition = function (this: Starts, ...args: Parameters<Starts['startViewTransition']>): ViewTransition {
    const transition = start.apply(this, args);
    let failed: unknown;
    transition.updateCallbackDone.catch((reason: unknown) => {
      failed = reason;
      if (!skipped(reason)) throw reason;
    });
    // ready and finished reject with the update callback's own failure too: said once, above.
    const quiet = (reason: unknown): void => {
      if (!skipped(reason) && reason !== failed) throw reason;
    };
    transition.ready.catch(quiet);
    transition.finished.catch(quiet);
    return transition;
  } as Starts['startViewTransition'];
}
