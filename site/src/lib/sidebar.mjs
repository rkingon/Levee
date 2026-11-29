// The sidebar is docs/sidebar.json's, and llms.txt and llms-full.txt follow it, so all three read it from here. The rules
// are a group of their own inside Reference, one page each.
import { manifest } from './source.mjs';

const item = (slug) => (slug === 'rules' ? { label: 'Rules', collapsed: true, items: [{ autogenerate: { directory: 'rules' } }] } : slug);

export const sidebar = manifest().sections.map(({ label, pages }) => ({ label, items: pages.map(item) }));

/** Old URLs, each to the page that took its content: the redirects Astro writes. */
export const redirects = (base) =>
	Object.fromEntries(Object.entries(manifest().redirects).map(([from, to]) => [`/${from}/`, `${base}${to ? to + '/' : ''}`]));
