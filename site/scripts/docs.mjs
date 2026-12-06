// What the docs' tests check, apart from running them (docs.test.mjs): every page's snippets are the source's, every guide
// follows the template, every link reaches a page and heading, every decision says what it is.
import fs from 'node:fs';
import path from 'node:path';
import { checkout, decisions, manifest, pages, read, root, rules, statuses } from '../src/lib/source.mjs';
import { expand, snippets, uncompiled } from '../src/lib/snippets.mjs';
import { anchor } from '../src/lib/sync.mjs';

/** Every markdown file a reader opens: the README and docs/, the examples' build output aside. */
export function markdownFiles(dir = 'docs') {
	const found = dir === 'docs' ? ['README.md'] : [];
	for (const e of fs.readdirSync(path.join(root, dir), { withFileTypes: true })) {
		const rel = `${dir}/${e.name}`;
		if (e.isDirectory()) {
			if (!['bin', 'obj', 'node_modules'].includes(e.name)) found.push(...markdownFiles(rel));
		} else if (e.name.endsWith('.md')) found.push(rel);
	}
	return found;
}

/** The files whose copy of a snippet isn't the source's. */
export function staleSnippets(all = snippets()) {
	return markdownFiles().filter((file) => expand(read(file), file, all) !== read(file));
}

/** Markdown without its code: what's a heading or a link there is one. */
export function prose(markdown) {
	let fenced = false;
	return markdown
		.split('\n')
		.map((line) => {
			if (/^\s*```/.test(line)) {
				fenced = !fenced;
				return '';
			}
			return fenced ? '' : line;
		})
		.join('\n');
}

/** A page's heading ids, as the site makes them: a repeated heading's id gets -1, -2. */
export function anchors(markdown, { from = 1 } = {}) {
	const seen = new Map();
	return new Set(
		[...prose(markdown).matchAll(/^(#{1,6}) (.+)$/gm)].filter(([, level]) => level.length >= from).map(([, , text]) => {
			const plain = text.replace(/\[([^\]]*)\]\([^)]*\)/g, '$1').replace(/`/g, '');
			const id = anchor(plain);
			const n = seen.get(id) ?? 0;
			seen.set(id, n + 1);
			return n ? `${id}-${n}` : id;
		}),
	);
}

// --- The guide template. ---

export const template = { first: ['Levee decides', 'You write'], last: ['What holds it', 'Your choice', 'Not here'] };

/** What's wrong with a guide's shape; nothing for one that follows the template, or is marked pending a rewrite. */
export function guideProblems(source, markdown, list = decisions()) {
	const state = /^<!-- guide: (stub|pending) -->$/m.exec(markdown)?.[1] ?? 'written';
	const sections = [...prose(markdown).matchAll(/^## (.+)$/gm)].map((m) => m[1]);
	const shaped =
		sections.length >= 5 &&
		template.first.every((h, i) => sections[i] === h) &&
		template.last.every((h, i) => sections[sections.length - 3 + i] === h) &&
		sections.filter((h) => [...template.first, ...template.last].includes(h)).length === 5;
	if (state === 'pending') return shaped ? [`${source} follows the template now: drop its <!-- guide: pending --> marker.`] : [];
	if (!shaped) {
		return [
			`${source}'s sections are ${sections.map((s) => `"${s}"`).join(', ')}: a guide opens with ${template.first.map((h) => `"## ${h}"`).join(', ')}, ` +
				`ends with ${template.last.map((h) => `"## ${h}"`).join(', ')}, and has its own sections between (docs/contributing.md).`,
		];
	}
	if (state === 'stub') return [];
	const body = (heading) => {
		const start = markdown.indexOf(`\n## ${heading}\n`);
		const end = markdown.indexOf('\n## ', start + 1);
		return markdown.slice(start + heading.length + 5, end < 0 ? undefined : end).trim();
	};
	const problems = [];
	const decides = body('Levee decides');
	const sentences = decides.replace(/`[^`]*`/g, 'code').split(/(?<=[.!?])\s+/).filter(Boolean).length;
	if (decides.includes('\n\n') || sentences < 2 || sentences > 3) {
		problems.push(`${source}'s "Levee decides" is ${sentences} sentences${decides.includes('\n\n') ? ' over several paragraphs' : ''}: one paragraph of 2-3, the opinion and why.`);
	}
	if (!/^<!-- snippet: /m.test(body('You write'))) problems.push(`${source}'s "You write" shows no compiled snippet (<!-- snippet: name -->).`);
	for (const line of uncompiled(markdown)) problems.push(`${source}:${line} shows C# no build compiled: pull it from a snippet of docs/Examples.`);
	if (!body('Your choice')) problems.push(`${source}'s "Your choice" is empty: name the hook, or say there's none, on purpose.`);
	const notHere = body('Not here');
	const declined = new Set(list.filter((d) => d.status === 'held' || d.status === 'declined').map((d) => d.file));
	const linked = [...notHere.matchAll(/\]\(decisions\/([^)#]+)\)/g)].map((m) => m[1]);
	if (notHere !== 'None yet.' && !linked.some((file) => declined.has(file))) {
		problems.push(`${source}'s "Not here" links no held or declined decision: link each, or say "None yet."`);
	}
	return problems;
}

// --- Links. ---

/** The site's pages, by slug, with the ids of their headings: a file's, or what the site generates. */
export function siteAnchors(tree = checkout, { from = 1 } = {}) {
	const { generated } = tree.manifest();
	const byslug = new Map(pages(tree).map((p) => [p.slug, anchors(tree.read(p.source), { from })]));
	const { list } = rules(tree);
	byslug.set('rules', new Set());
	for (const rule of list) byslug.set(`rules/${rule.slug}`, anchors(rule.body));
	const all = decisions(tree);
	const labels = { open: 'Open', built: 'Built', held: 'Held: the consumer changes', declined: 'Declined' };
	// A status's section is written only when a decision has it (sync.mjs).
	const page = (wanted) => {
		const listed = all.filter((d) => wanted.includes(d.status));
		return new Set([...wanted.filter((s) => listed.some((d) => d.status === s)).map((s) => anchor(labels[s])), ...listed.map((d) => anchor(d.title))]);
	};
	byslug.set('decisions', page(statuses));
	byslug.set('decisions/why-not', page(['declined', 'held']));
	for (const slug of Object.keys(generated)) if (!byslug.has(slug)) throw new Error(`No anchors for the generated page ${slug}.`);
	return byslug;
}

const site = /^https:\/\/rkingon\.github\.io\/Levee\/(?!v\/)([^#]*?)\/?(?:#(.*))?$/;

/** Each link in `file` that leads nowhere: a file that isn't there, a heading a page doesn't have, a page the site doesn't serve. */
export function brokenLinks(file, markdown = read(file), pagesAnchors = siteAnchors()) {
	const broken = [];
	for (const [, target] of prose(markdown).matchAll(/\]\(([^)\s]+)\)/g)) {
		if (/^mailto:/.test(target)) continue;
		const onSite = site.exec(target);
		if (onSite) {
			const [, slug, hash] = onSite;
			if (slug === '' || slug === 'llms.txt') continue;
			const ids = pagesAnchors.get(slug);
			if (!ids) broken.push(`${file}: ${target} is no page the site serves.`);
			else if (hash && !ids.has(hash)) broken.push(`${file}: ${target} is no heading of ${slug}.`);
			continue;
		}
		if (/^https?:/.test(target)) continue;
		const [rel, hash] = target.split('#');
		const resolved = rel ? path.posix.normalize(path.posix.join(path.posix.dirname(file), rel)) : file;
		const full = path.join(root, resolved);
		if (!fs.existsSync(full)) {
			broken.push(`${file}: ${target} is no file (${resolved}).`);
			continue;
		}
		if (hash && resolved.endsWith('.md') && !anchors(read(resolved)).has(hash)) broken.push(`${file}: ${target} is no heading of ${resolved}.`);
	}
	return broken;
}

/** Every file a reader follows links in: the pages the site publishes, the rules, the decisions, the README and the changelog. */
export function linkedFiles() {
	const archive = path.join(root, 'docs/changelog');
	const archived = fs.existsSync(archive) ? fs.readdirSync(archive).filter((f) => f.endsWith('.md')).map((f) => `docs/changelog/${f}`) : [];
	return ['README.md', ...pages().map((p) => p.source), 'docs/rules.md', ...decisions().map((d) => `docs/decisions/${d.file}`), 'CHANGELOG.md', ...archived];
}

// --- Decisions. ---

export const sources = ['app-a', 'app-b', 'app-c', 'apps', 'a consumer', 'a trial', 'an audit', 'the maintainer', 'a fork'];

export function decisionProblems(list = decisions()) {
	const problems = [];
	const slugs = new Set(list.map((d) => d.slug));
	for (const d of list) {
		const at = `docs/decisions/${d.file}`;
		if (!statuses.includes(d.status)) problems.push(`${at}: status "${d.status}" isn't one of ${statuses.join(', ')}.`);
		// `next` until the release that ships it stamps its version (.keybump/config.json).
		if (d.release !== 'next' && !/^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$/.test(d.release ?? '')) problems.push(`${at}: release "${d.release}" isn't a version, or next.`);
		if (!sources.includes(d.from)) problems.push(`${at}: from "${d.from}" isn't one of ${sources.join(', ')}.`);
		if (d.supersedes && !slugs.has(d.supersedes)) problems.push(`${at}: supersedes ${d.supersedes}, which isn't a decision.`);
		if (!/^\*\*Why:\*\* /m.test(d.body)) problems.push(`${at}: says no **Why:**.`);
		const keys = Object.keys(d).filter((k) => !['file', 'slug', 'title', 'body'].includes(k));
		for (const k of keys) if (!['status', 'release', 'from', 'supersedes'].includes(k)) problems.push(`${at}: front matter has ${k}, which no decision has.`);
	}
	return problems;
}

/** The pages written in full outside the guides: the start pages and the README, held as a written guide's code is. */
export function startPages() {
	const start = manifest().sections.find((s) => s.label === 'Start').pages.map((slug) => `docs/${slug}.md`);
	return ['README.md', ...start];
}
