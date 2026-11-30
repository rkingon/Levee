import htmx from 'htmx.org';

/**
 * Every swap (a morph, a boosted navigation, a fragment) as a view transition where the browser has them, so what changes
 * cross-fades rather than jumps; never for a reader who asked for less motion, nor in a web that turned them off
 * (`LeveeWebOptions.ViewTransitions`, which `<ViteAssets />` writes as a meta tag). One swap opts out with `transition:false`
 * in its `hx-swap`. A navigation between pages is the stylesheet's (`@view-transition` in theme.css).
 */
export function followViewTransitions(): void {
  htmx.config.globalViewTransitions = document.querySelector('meta[name="levee-view-transitions"]')?.getAttribute('content') !== 'off';
  const reduced = window.matchMedia('(prefers-reduced-motion: reduce)');
  document.addEventListener('htmx:beforeTransition', (event) => {
    if (reduced.matches) event.preventDefault();
  });
}
