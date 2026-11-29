// Pages and headings that moved, so a link a release published still lands (docs/sidebar.json's "moved"): a page that's
// gone redirects, a fragment to its new page and heading; a page that stayed sends a fragment it no longer has on.
import { base, manifest } from './source.mjs';

/** Where a moved fragment's target is read: a page and heading of this tree, or a URL outside it. */
export const href = (target) => (/^https?:/.test(target) ? target : base + target);

/** The pages that are gone, each with where it went and its fragments' new places. */
export const gone = () =>
	Object.entries(manifest().moved)
		.filter(([, m]) => m.to !== undefined)
		.map(([slug, m]) => ({
			slug,
			to: base + (m.to ? `${m.to}/` : ''),
			fragments: Object.fromEntries(Object.entries(m.fragments ?? {}).map(([id, target]) => [id, href(target)])),
		}));

/** A page that stayed, and the fragments it no longer has, each to its new place. */
export const stayed = (slug) => {
	const m = manifest().moved[slug];
	return m && m.to === undefined ? Object.fromEntries(Object.entries(m.fragments).map(([id, target]) => [id, href(target)])) : undefined;
};
