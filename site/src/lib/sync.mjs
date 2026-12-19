import fs from 'node:fs';
import path from 'node:path';
import { base, decisions, front, mapProse, origin, ownRef, ownTree, pages as published, read, repo, root, rules, statuses } from './source.mjs';
import { expand, snippets } from './snippets.mjs';
import { ref, versioned } from './llms.mjs';

const out = path.join(root, 'site/src/content/docs');
const frontPage = path.join(root, 'site/src/content/front.md');

/** As github-slugger makes a heading's id, which is the site's (and Brief.Anchor's, in the tool). */
export const anchor = (heading) =>
	heading
		.toLowerCase()
		.replace(/[^\p{L}\p{M}\p{N}\p{Pc}\- ]/gu, '')
		.replace(/ /g, '-');

// A page's own description is its first sentence of prose, past its headings, markers and code.
function summary(body) {
	let fenced = false;
	const prose = body.split('\n').filter((line) => {
		if (/^\s*(```|:::)/.test(line)) {
			fenced = !fenced;
			return false;
		}
		return !fenced && !/^(#|<!--|\||- |>)/.test(line.trim());
	});
	const paragraph = prose.join('\n').trim().split(/\n\s*\n/)[0].replace(/\s*\n\s*/g, ' ').replace(/\[([^\]]*)\]\([^)]*\)/g, '$1');
	const line = /^.+?\.(?=\s|$)/.exec(paragraph)?.[0] ?? paragraph;
	return line[0].toUpperCase() + line.slice(1);
}

export function linkTargets(pages, list) {
	const targets = new Map(pages.map((p) => [p.source, `${p.slug}/`]));
	targets.set('docs/rules.md', 'rules/');
	targets.set('docs/decisions', 'decisions/');
	const { ids } = decisionAnchors(list);
	for (const d of list) targets.set(`docs/decisions/${d.file}`, `decisions/#${ids.get(d.slug)}`);
	return targets;
}

export const label = { open: 'Open', built: 'Built', held: 'Held: the consumer changes', declined: 'Declined' };

/**
 * The ids a page listing `wanted`'s decisions gives its headings, in its order: each status's, then its decisions' titles, a
 * title a heading above took first suffixed -1, -2, as github-slugger does. Two decisions of one title (one superseding the
 * other) are each linked at their own, as the tool opens them.
 */
export function decisionAnchors(list, wanted = statuses) {
	const taken = new Set();
	const unique = (heading) => {
		const id = anchor(heading);
		let at = id;
		for (let n = 1; taken.has(at); n++) at = `${id}-${n}`;
		taken.add(at);
		return at;
	};
	const ids = new Map();
	for (const status of wanted) {
		const listed = list.filter((d) => d.status === status);
		if (!listed.length) continue;
		unique(label[status]);
		for (const d of listed) ids.set(d.slug, unique(d.title));
	}
	return { ids, all: taken };
}

// Repository links keep readers on the rendered page when one exists: a rule's section on its own page, a decision at its
// heading, anything else at its source in this version's tree. The rules are each a page of their own, so a rule's link to
// another's section in docs/rules.md is to that rule's page, never an anchor of the page it's on.
export function relinker(targets) {
	return (markdown, source) =>
		mapProse(markdown, (line) =>
			ownRef(ownTree(line, origin), ref).replace(/\]\(([^)\s]+)\)/g, (whole, target) => {
				const own = source === 'docs/rules.md' && /^#(levee\d{3})/.exec(target);
				if (own) return `](${base}rules/${own[1]}/)`;
				if (/^(https?:|mailto:|#)/.test(target)) return whole;
				const [file, hash = ''] = target.split(/(?=#)/);
				const resolved = path.posix.normalize(path.posix.join(path.posix.dirname(source), file)).replace(/\/$/, '');
				const rule = resolved === 'docs/rules.md' && /^#(levee\d{3})/.exec(hash);
				if (rule) return `](${base}rules/${rule[1]}/)`;
				const slug = targets.get(resolved);
				if (!slug) return `](${repo}/blob/${ref}/${resolved}${hash})`;
				return `](${base}${slug.includes('#') ? slug : slug + hash})`;
			}),
		);
}

// What only the repository's readers need: the markers a page's tooling reads.
const unmarked = (markdown) => markdown.replace(/^<!-- (guide|generated|end-generated|runs)[^>]*-->\n\n?/gm, '');

const stub = `:::caution[Stub]
This guide is outlined, not yet written: each section says what it will hold, and links what's documented elsewhere today.
:::

`;

function frontmatter(fields) {
	return '---\n' + Object.entries(fields).map(([k, v]) => `${k}: ${JSON.stringify(v)}`).join('\n') + '\n---\n\n';
}

function write(slug, fields, body) {
	const file = path.join(out, slug + '.md');
	fs.mkdirSync(path.dirname(file), { recursive: true });
	fs.writeFileSync(file, frontmatter(fields) + body.trim() + '\n');
}

const edit = (source) => `${repo}/edit/main/${source}`;

// Each decision page renders every decision against the same list: its anchors are read once.
const anchored = new WeakMap();
const anchorsOf = (list) => anchored.get(list) ?? anchored.set(list, decisionAnchors(list)).get(list);

export function decision(d, list) {
	const superseded = d.supersedes && list.find((x) => x.slug === d.supersedes);
	if (d.supersedes && !superseded) throw new Error(`docs/decisions/${d.file} supersedes ${d.supersedes}, which isn't a decision.`);
	const { ids } = anchorsOf(list);
	// Only the later file names the link, so the earlier one is told of it here: read alone, it would answer as if it still held.
	const later = list.filter((x) => x.supersedes === d.slug).map((x) => `[${x.title}](#${ids.get(x.slug)})`);
	const partly = d.body.startsWith('Partly superseded by ') ? 'partly ' : '';
	const meta = [
		`*${d.status}*`,
		d.release,
		d.from && `from ${d.from}`,
		superseded && `supersedes [${superseded.title}](#${ids.get(superseded.slug)})`,
		later.length && `${partly}superseded by ${later.join(', ')}`,
	];
	return `### ${d.title}\n\n${meta.filter(Boolean).join(' · ')}\n\n${d.body}`;
}

/** The decisions page and the why-not page, as their text: what `decisionPages` writes. */
export function decisionPageTexts(list, relink) {
	const by = (status) => list.filter((d) => d.status === status);
	for (const d of list) {
		if (!statuses.includes(d.status)) throw new Error(`docs/decisions/${d.file} has status "${d.status}", not one of ${statuses.join(', ')}.`);
	}
	const sections = (wanted, render = (d) => relink(decision(d, list), `docs/decisions/${d.file}`)) =>
		wanted
			.filter((s) => by(s).length)
			.map((s) => `## ${label[s]}\n\n` + by(s).map(render).join('\n\n'))
			.join('\n\n');
	// The answer alone, its why a link away: the combined download carries each decision's whole text once, on Decisions. A
	// superseded decision's answer is its lead naming what superseded it.
	const { ids } = anchorsOf(list);
	const linked = (d) =>
		`### ${d.title}\n\n` + relink(d.body.split(/\n\s*\n/)[0], `docs/decisions/${d.file}`) + ` [Why →](${base}decisions/#${ids.get(d.slug)})`;
	const counts = statuses.map((s) => `${by(s).length} ${s}`).join(', ');
	return {
		index:
			`What apps, audits and trials asked of Levee, and the forks in its design: what it does, and why. A request Levee doesn't take stays here, so the next app that asks reads the reason instead of rediscovering it. ${counts}; each is a file in [docs/decisions](${repo}/tree/${ref}/docs/decisions).\n\n` +
			sections(statuses),
		whyNot:
			"Levee is opinionated on purpose: these are the requests it answered by keeping its shape. Each says what to write instead; its link has why.\n\n" +
			sections(['declined', 'held'], linked),
	};
}

function decisionPages(list, relink) {
	const { index, whyNot } = decisionPageTexts(list, relink);
	write('decisions/index', { title: 'Decisions', description: 'Every request and fork Levee answered: built, held, declined or open, and why.', editUrl: false }, index);
	write(
		'decisions/why-not',
		{ title: "Why doesn't Levee…?", description: "What Levee declined, or holds while the consumer changes its side, and why.", editUrl: false },
		whyNot,
	);
}

function sync() {
	fs.rmSync(out, { recursive: true, force: true });
	const pages = published();
	const list = decisions();
	const relink = relinker(linkTargets(pages, list));
	const all = snippets();

	for (const { source, slug } of pages) {
		const markdown = versioned(expand(read(source), source, all, { strip: true }));
		const h1 = /^# (.+)$/m.exec(markdown);
		if (!h1) throw new Error(`${source} has no "# Title".`);
		const body = unmarked(markdown.replace(h1[0], ''));
		const isStub = /^<!-- guide: stub -->$/m.test(markdown);
		write(slug, { title: h1[1], description: summary(body), editUrl: edit(source) }, (isStub ? stub : '') + relink(body, source));
	}

	const { intro, list: rulesList } = rules();
	const table = ['| Rule | Title |', '|---|---|', ...rulesList.map((r) => `| [${r.id}](${base}rules/${r.slug}/) | ${r.title} |`)];
	write(
		'rules/index',
		{ title: 'Rules', description: summary(intro), editUrl: edit('docs/rules.md'), sidebar: { label: 'All rules', order: 0 } },
		relink(expand(intro, 'docs/rules.md', all, { strip: true }), 'docs/rules.md') + '\n\n' + table.join('\n'),
	);
	rulesList.forEach((rule, i) => {
		write(
			`rules/${rule.slug}`,
			{ title: `${rule.id}: ${rule.title}`, editUrl: edit('docs/rules.md'), sidebar: { label: rule.id, order: i + 1 } },
			`**The build says:**\n\n${rule.says}\n\n` + relink(expand(rule.body, 'docs/rules.md', all, { strip: true }), 'docs/rules.md'),
		);
	});

	decisionPages(list, relink);
	fs.writeFileSync(frontPage, relink(front(), 'README.md') + '\n');
}

export const sources = ['docs', 'README.md', 'src/Levee.Analyzers/Descriptors.cs'];

export function leveeDocs() {
	return {
		name: 'levee-docs',
		hooks: {
			'astro:config:setup': ({ addWatchFile, logger }) => {
				sync();
				for (const source of sources) addWatchFile(path.join(root, source));
				logger.info(`Generated src/content/docs from the repository Markdown.`);
			},
		},
	};
}
