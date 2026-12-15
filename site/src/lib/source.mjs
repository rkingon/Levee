import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import sidebarJson from '../../../docs/sidebar.json' with { type: 'json' };

export const repo = 'https://github.com/rkingon/Levee';
export const site = 'https://rkingon.github.io';
// The deploy builds each release from its tag at /v/<version>/ (scripts/versions.mjs); a build given no base is the root.
export const base = process.env.LEVEE_DOCS_BASE ?? '/Levee/';
export const origin = site + base;
export const versions = `${site}/Levee/v/`;

// A page's link to the site reads its own tree, as its relative links do: a release's docs never send a reader to another's.
export const ownTree = (line, to) => line.replace(/https:\/\/rkingon\.github\.io\/Levee\/(?!v\/)/g, to);
// A page's link to main's files on GitHub reads the tree it's built from, which main moves on from.
export const ownRef = (line, ref) => line.replace(/https:\/\/github\.com\/rkingon\/Levee\/(blob|tree)\/main\//g, `${repo}/$1/${ref}/`);
export const description =
	"Built for agents. Governed by architecture. Levee is the .NET framework that makes an app's architecture decisions, holds them in the build and the database, and leaves each choice that's the app's own (who may do what, who the caller is, which adapter serves a port, its public API) to one hook.";
export const root = fileURLToPath(new URL('../../../', import.meta.url));
// A checkout may have CRLF line ends (core.autocrlf); every parser here reads LF.
export const lf = (text) => text.replace(/\r\n/g, '\n');
export const read = (relative) => lf(fs.readFileSync(path.join(root, relative), 'utf8'));

// What the README and the landing page both say, written once in the README.
export function front(tree = checkout) {
	const block = /^<!-- front -->\n([\s\S]*?)\n<!-- end-front -->$/m.exec(tree.read('README.md'));
	if (!block) throw new Error('README.md has no <!-- front --> … <!-- end-front --> block, which the landing page shows.');
	return block[1].trim();
}

// The site's pages, sections and old URLs, in the order the sidebar and llms.txt list them: docs/sidebar.json, which
// the C# tests read too, so a page a brief or a link names is one the site serves.
// Imported rather than read, so the bundled llms.txt page carries it.
export const manifest = () => sidebarJson;

// The files the docs are read from: this checkout, or a release's tag (scripts/moved.mjs reads each tag's as it published).
export const checkout = {
	manifest,
	read,
	exists: (relative) => fs.existsSync(path.join(root, relative)),
	list: (dir) => fs.readdirSync(path.join(root, dir)),
};

/** Every page published from a file: `docs/<slug>.md`, in its section. Generated pages (rules, decisions) are the manifest's. */
export function pages(tree = checkout) {
	const { sections, generated } = tree.manifest();
	return sections.flatMap(({ label, guides, pages }) =>
		pages
			.filter((slug) => !(slug in generated))
			.map((slug) => {
				const source = `docs/${slug}.md`;
				if (!tree.exists(source)) throw new Error(`docs/sidebar.json lists ${slug}, but ${source} doesn't exist.`);
				return { source, slug, section: label, guide: guides === true };
			}),
	);
}

// Code samples keep their text as written; only prose is rewritten.
export function mapProse(markdown, map) {
	let fenced = false;
	return markdown
		.split('\n')
		.map((line) => {
			if (/^\s*```/.test(line)) fenced = !fenced;
			return fenced ? line : map(line);
		})
		.join('\n');
}

/** docs/rules.md's sections, each with what the build says for it (docs/reference/rule-messages.md, generated). */
export function rules(tree = checkout) {
	const sections = [];
	let current = { lines: [] };
	let fenced = false;
	for (const line of tree.read('docs/rules.md').split(/\r?\n/)) {
		if (/^\s*```/.test(line)) fenced = !fenced;
		if (!fenced && line.startsWith('## ')) {
			const match = /^## (LEVEE\d{3}): (.+)$/.exec(line);
			if (!match) throw new Error(`Unexpected rule heading: ${line}`);
			sections.push(current);
			current = { id: match[1], slug: match[1].toLowerCase(), title: match[2], lines: [] };
		} else {
			current.lines.push(line);
		}
	}
	sections.push(current);
	const intro = sections.shift().lines.slice(1).join('\n').trim();
	const messages = new Map(
		tree
			.read('docs/reference/rule-messages.md')
			.split(/^## /m)
			.slice(1)
			.map((section) => [/^(LEVEE\d{3})/.exec(section)[1], section.slice(section.indexOf('\n') + 1).trim()]),
	);
	return {
		intro,
		list: sections.map(({ lines, ...rule }) => {
			if (!messages.has(rule.id)) throw new Error(`${rule.id} has no messages in docs/reference/rule-messages.md: regenerate it.`);
			return { ...rule, says: messages.get(rule.id), body: lines.join('\n').trim() };
		}),
	};
}

/** A decision file's front matter, title and body. */
export function parseDecision(file, text) {
	const match = /^---\n([\s\S]*?)\n---\n\n# (.+)\n\n([\s\S]+)$/.exec(lf(text));
	if (!match) throw new Error(`docs/decisions/${file} isn't front matter, a "# " title, then its answer and why.`);
	const fields = Object.fromEntries(match[1].split('\n').map((l) => /^(\w+): (.*)$/.exec(l)?.slice(1) ?? [l, undefined]));
	return { file, slug: file.replace(/\.md$/, ''), ...fields, title: match[2], body: match[3].trim() };
}

/** docs/decisions/*.md: each file's front matter, title and body. */
export function decisions(tree = checkout) {
	return tree
		.list('docs/decisions')
		.filter((f) => f.endsWith('.md'))
		.sort()
		.map((file) => parseDecision(file, tree.read(`docs/decisions/${file}`)));
}

export const statuses = ['open', 'built', 'held', 'declined'];

// The landing example should change whenever the compiler's instructions do.
export function saveChangesDiagnostic(source) {
	const descriptor = /DiagnosticDescriptor Transaction = Rule\(\s*"(LEVEE004)",\s*"[^"]+",\s*"([^"]+)"/.exec(source);
	const format = /new\(id, title, \$"([^"]+)"/.exec(source);
	if (!descriptor || !format) throw new Error('Cannot read the transaction diagnostic from Descriptors.cs');
	return format[1].replace('{message}', descriptor[2].replace('{0}', 'DbContext.SaveChanges')).replace('{id}', descriptor[1]);
}
