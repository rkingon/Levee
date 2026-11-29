// Runs after `astro build`: the llms files are what agents read instead of the site, so a gap in them is a broken site.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { origin, pages as publishedPages, read, root, rules } from '../src/lib/source.mjs';
import { sidebar } from '../src/lib/sidebar.mjs';
import mermaid from 'mermaid';

const dist = fileURLToPath(new URL('../dist/', import.meta.url));
const failures = [];
const fail = (message) => failures.push(message);

function load(name) {
	const file = path.join(dist, name);
	if (!fs.existsSync(file)) {
		fail(`${name} wasn't built.`);
		return '';
	}
	return fs.readFileSync(file, 'utf8');
}

// Code may hold generics and XML; only prose is held to plain markdown.
function prose(markdown) {
	let fenced = false;
	return markdown
		.split('\n')
		.filter((line) => {
			if (/^\s*```/.test(line)) {
				fenced = !fenced;
				return false;
			}
			return !fenced;
		})
		.map((line) => line.replace(/`[^`]*`/g, ''))
		.join('\n');
}

// What's expected is what the site publishes, not what the sidebar lists: the llms files follow the sidebar, so a page the
// sidebar leaves out would be left out of both and agreed on.
const published = publishedPages();
const named = new Set(sidebar.flatMap(({ items }) => items.filter((item) => typeof item === 'string')));
for (const { source, slug } of published) {
	if (!named.has(slug)) fail(`the sidebar doesn't list ${source} (${slug}), so neither the site's navigation nor the llms files have it.`);
}
for (const slug of named) {
	if (!published.some((page) => page.slug === slug)) fail(`the sidebar lists ${slug}, which no page in the repository is.`);
}
const ruleList = rules().list;
const urls = [...published.map(({ slug }) => `${origin}${slug}/`), `${origin}rules/`, ...ruleList.map((r) => `${origin}rules/${r.slug}/`)];

const index = load('llms.txt');
const full = load('llms-full.txt');
const small = load('llms-small.txt');

for (const [name, text] of [['llms.txt', index], ['llms-full.txt', full], ['llms-small.txt', small]]) {
	if (!/^# .+\n\n> .+\n\nVersion: \S+\./.test(text)) fail(`${name} doesn't open with its title, description and version.`);

	const body = prose(text);
	const html = /<\/?(?:[a-z][a-z0-9]*)(?:\s[^>]*)?\/?>/gi;
	for (const [tag] of body.matchAll(html)) fail(`${name} has HTML in its prose: ${tag}`);
	for (const line of body.split('\n')) if (/^(import|export)\s/.test(line)) fail(`${name} has an MDX line: ${line}`);
	for (const [, target] of body.matchAll(/\]\(([^)\s]+)\)/g)) {
		if (!/^(https?:|mailto:)/.test(target)) fail(`${name} has a relative link: ${target}`);
	}
}

for (const url of urls) {
	if (!index.includes(`](${url})`)) fail(`llms.txt doesn't link ${url}`);
	if (!full.includes(`\nURL: ${url}\n`)) fail(`llms-full.txt doesn't have the page ${url}`);
}
const pages = full.match(/^URL: /gm)?.length ?? 0;
if (pages !== urls.length) fail(`llms-full.txt has ${pages} pages; the repository's pages and docs/rules.md are ${urls.length}.`);
// Each page runs from its URL line to the next page's title; a title over nothing is a page lost.
for (const page of full.split(/^URL: /m).slice(1)) {
	const [url, ...rest] = page.split('\n');
	if (!rest.join('\n').replace(/\n# [^\n]*\n*$/, '').trim()) fail(`llms-full.txt has no body for ${url}`);
}
const reference = new Set(sidebar.find(({ label }) => label === 'Reference').items.map((slug) => `${origin}${slug}/`));
for (const url of urls) {
	if (small.includes(`\nURL: ${url}\n`) === reference.has(url)) fail(`llms-small.txt ${reference.has(url) ? 'has' : "doesn't have"} ${url}`);
}
for (const { id, title } of ruleList) {
	if (!full.includes(`\n# ${id}: ${title}\n`)) fail(`llms-full.txt doesn't have ${id} under its title.`);
}

// The trials are an answer key: none of their text is docs.
const trials = path.join(root, 'docs/trials');
for (const file of fs.existsSync(trials) ? fs.readdirSync(trials) : []) {
	const lines = read(`docs/trials/${file}`).split('\n').map((l) => l.trim()).filter((l) => l.length >= 40);
	for (const [name, text] of [['llms-full.txt', full], ['llms-small.txt', small]]) {
		const leaked = lines.find((line) => text.includes(line));
		if (leaked) fail(`${name} has docs/trials/${file}: ${leaked}`);
	}
}
for (const [name, text] of [['llms.txt', index], ['llms-full.txt', full], ['llms-small.txt', small]]) {
	if (text.includes('docs/trials')) fail(`${name} names docs/trials.`);
}

// The site renders a diagram in the browser, so a fence Mermaid can't parse builds clean and shows an error to readers.
for (const { source } of published) {
	for (const [, diagram] of read(source).matchAll(/^```mermaid\n([\s\S]*?)\n```/gm)) {
		try {
			await mermaid.parse(diagram);
		} catch (e) {
			fail(`${source} has a Mermaid diagram that doesn't parse: ${String(e.message).split('\n').slice(0, 3).join(' ')}`);
		}
	}
}

if (failures.length) {
	console.error(failures.map((f) => `check-llms: ${f}`).join('\n'));
	process.exit(1);
}
console.log(`check-llms: llms.txt, llms-full.txt and llms-small.txt hold ${urls.length} pages, ${ruleList.length} rules.`);
