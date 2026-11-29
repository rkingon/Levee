// What every release published, so a link to it still lands: each page's slug and its headings' ids, read from the
// release's own tag, as that release's site named them.
import { execFileSync } from 'node:child_process';
import { manifest, root } from '../src/lib/source.mjs';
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

/** A release's slug for each markdown file it published: README.md was the overview, docs/README.md the docs' index. */
const slugOf = (file) => (file === 'README.md' ? 'overview' : file === 'docs/README.md' ? 'docs' : /^docs\/([^/]+)\.md$/.exec(file)?.[1]);

/** Every slug and fragment the released sites published, beside the rules' own pages, with the tags that did. */
export function published(tags = releasedTags()) {
	const found = new Map();
	for (const tag of tags) {
		const files = git('ls-tree', '--name-only', tag, '--', 'README.md', 'docs/').split('\n').filter((f) => f.endsWith('.md'));
		for (const file of files) {
			const slug = slugOf(file);
			if (!slug || slug === 'rules' || file.startsWith('docs/trials')) continue;
			// The title is the page's front matter on the site, so only a section's heading had an id.
			const ids = [...anchors(git('show', `${tag}:${file}`), { from: 2 })];
			for (const id of ['', ...ids]) {
				const key = `${slug}#${id}`;
				found.set(key, [...(found.get(key) ?? []), tag]);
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
