// What every release published, so a link to it still lands: each page's slug and its headings' ids, read from the
// release's own tag, as that release's site named them.
import { execFileSync } from 'node:child_process';
import { lf, manifest, root } from '../src/lib/source.mjs';
import { anchors, siteAnchors } from './docs.mjs';

const git = (...args) => execFileSync('git', args, { cwd: root, encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] });

/** The release tags that had a site. */
export function releasedTags() {
	return git('tag', '--list', 'v*')
		.split('\n')
		.filter(Boolean)
		.filter((tag) => {
			try {
				git('cat-file', '-e', `${tag}:site/package.json`);
				return true;
			} catch {
				return false;
			}
		});
}

/** A tag's docs, read as the checkout's are. */
export function tagged(tag) {
	const files = new Set(git('ls-tree', '-r', '--name-only', tag, '--', 'README.md', 'docs').split('\n').filter(Boolean));
	const read = (relative) => lf(git('show', `${tag}:${relative}`));
	return {
		read,
		exists: (relative) => files.has(relative),
		list: (dir) => [...new Set([...files].filter((f) => f.startsWith(`${dir}/`)).map((f) => f.slice(dir.length + 1).split('/')[0]))],
		manifest: () => JSON.parse(read('docs/sidebar.json')),
	};
}

/** Before docs/sidebar.json, a release published every markdown file: README.md as the overview, docs/README.md as the docs' index. */
const slugOf = (file) => (file === 'README.md' ? 'overview' : file === 'docs/README.md' ? 'docs' : /^docs\/([^/]+)\.md$/.exec(file)?.[1]);

/** A release's slugs, each with its headings' ids: a sidebar tag's as its own manifest published them, beside its old URLs. */
function release(tree) {
	if (!tree.exists('docs/sidebar.json')) {
		const files = ['README.md', ...tree.list('docs').map((name) => `docs/${name}`)].filter((f) => f.endsWith('.md') && tree.exists(f));
		return files
			.map((file) => [slugOf(file), file])
			.filter(([slug, file]) => slug && slug !== 'rules' && !file.startsWith('docs/trials'))
			// The title is the page's front matter on the site, so only a section's heading had an id.
			.map(([slug, file]) => [slug, anchors(tree.read(file), { from: 2 })]);
	}
	const moved = Object.entries(tree.manifest().moved).map(([slug, m]) => [slug, new Set(Object.keys(m.fragments ?? {}))]);
	return [...siteAnchors(tree, { from: 2 }), ...moved];
}

/** Every slug and fragment the released sites published, with the tags that did; before the sidebar, beside the rules' pages. */
export function published(tags = releasedTags(), treeOf = tagged) {
	const found = new Map();
	for (const tag of tags) {
		for (const [slug, ids] of release(treeOf(tag))) {
			for (const id of ['', ...ids]) {
				const key = `${slug}#${id}`;
				if (!found.get(key)?.includes(tag)) found.set(key, [...(found.get(key) ?? []), tag]);
			}
		}
	}
	return found;
}

/** Whether a site-relative target ("quickstart/#packages", "failures/") or a URL outside the site is somewhere. */
export function reaches(target, site = siteAnchors()) {
	if (/^https?:/.test(target)) return true;
	const [slug, id] = target.replace(/\/(#|$)/, '$1').split('#');
	return site.has(slug) && (!id || site.get(slug).has(id));
}

/** Whether a link to `slug#id` a release published lands on a page and heading today. */
export function lands(key, site = siteAnchors(), moved = manifest().moved) {
	const [slug, id] = key.split('#');
	const m = moved[slug];
	if (m?.fragments?.[id]) return reaches(m.fragments[id], site);
	if (site.has(slug) && m?.to === undefined) return !id || site.get(slug).has(id);
	if (m?.to !== undefined) return !id || (m.to !== '' && site.get(m.to)?.has(id) === true);
	return false;
}
