// Runs after `astro build`: the llms files are what agents read instead of the site, so a gap in them is a broken site.
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import mermaid from 'mermaid';
import { manifest, origin, pages as publishedPages, read, rules } from '../src/lib/source.mjs';
import { smallWithout } from '../src/lib/llms.mjs';
import { leaks, quoted } from './leaks.mjs';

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
		.join('\n')
		// A code span may wrap onto the next line, as markdown allows.
		.replace(/`[^`]*`/g, '');
}

// What's expected is every page the manifest publishes, the generated ones included: the llms files follow the sidebar,
// so a page it left out would be left out of both and agreed on.
const { sections, generated } = manifest();
const published = publishedPages();
for (const { slug } of published) {
	if (!sections.some(({ pages }) => pages.includes(slug))) fail(`docs/sidebar.json publishes ${slug} in no section.`);
}
const ruleList = rules().list;
const generatedUrls = Object.keys(generated).filter((slug) => slug !== 'rules').map((slug) => `${origin}${slug}/`);
const urls = [
	...published.map(({ slug }) => `${origin}${slug}/`),
	...generatedUrls,
	`${origin}rules/`,
	...ruleList.map((r) => `${origin}rules/${r.slug}/`),
];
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

for (const [name, text] of [['llms-full.txt', full], ['llms-small.txt', small]]) {
	if (text.includes('@<version>')) fail(`${name} shows the tool's version as <version>, not the one these docs are.`);
}
for (const url of urls) {
	if (!index.includes(`](${url})`)) fail(`llms.txt doesn't link ${url}`);
	if (!full.includes(`\nURL: ${url}\n`)) fail(`llms-full.txt doesn't have the page ${url}`);
}
const pages = full.match(/^URL: /gm)?.length ?? 0;
if (pages !== urls.length) fail(`llms-full.txt has ${pages} pages; docs/sidebar.json's and docs/rules.md's are ${urls.length}.`);
// Each page runs from its URL line to the next page's title; a title over nothing is a page lost.
for (const page of full.split(/^URL: /m).slice(1)) {
	const [url, ...rest] = page.split('\n');
	if (!rest.join('\n').replace(/\n# [^\n]*\n*$/, '').trim()) fail(`llms-full.txt has no body for ${url}`);
}
const left = new Set(
	sections.filter(({ label }) => smallWithout.includes(label)).flatMap(({ pages }) => pages.filter((slug) => slug !== 'rules').map((slug) => `${origin}${slug}/`)),
);
for (const url of urls) {
	if (small.includes(`\nURL: ${url}\n`) === left.has(url)) fail(`llms-small.txt ${left.has(url) ? 'has' : "doesn't have"} ${url}`);
}
for (const { id, title } of ruleList) {
	if (!full.includes(`\n# ${id}: ${title}\n`)) fail(`llms-full.txt doesn't have ${id} under its title.`);
}

// The trials are an answer key, kept in a private repository: no run of their words is docs. CI has no checkout of it.
const trials = process.env.LEVEE_TRIALS ?? path.join(os.homedir(), 'levee-trials/repo/trials');
if (fs.existsSync(trials)) {
	for (const file of fs.readdirSync(trials).filter((f) => f.endsWith('.md'))) {
		const trial = fs.readFileSync(path.join(trials, file), 'utf8');
		for (const [name, text] of [['llms-full.txt', full], ['llms-small.txt', small]]) {
			const leaked = leaks(trial, text).filter((run) => !quoted.some((ours) => ours.includes(run)));
			if (leaked.length) fail(`${name} has words of the trial ${file}: "${leaked.slice(0, 3).join('", "')}"`);
		}
	}
} else {
	console.log(`check-llms: no trials at ${trials} (LEVEE_TRIALS), so the leak check is skipped.`);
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
