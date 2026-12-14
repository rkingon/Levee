// Runs after `astro build`: llms.txt is what an agent reads instead of the site's HTML, so a page it leaves out is a broken site.
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import DOMPurify from 'dompurify';
import mermaid from 'mermaid';
import { manifest, origin, pages as publishedPages, read, rules } from '../src/lib/source.mjs';
import { leaks, quoted } from './leaks.mjs';

// Node has no DOM for DOMPurify, which a flowchart's parse calls to sanitize its labels; a parse only checks the syntax.
if (typeof DOMPurify.addHook !== 'function') {
	Object.assign(DOMPurify, { addHook() {}, removeHook() {}, removeHooks() {}, removeAllHooks() {}, sanitize: (text) => text });
}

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

// What's expected is every page the manifest publishes, the generated ones included: llms.txt follows the sidebar,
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

for (const [name, text] of [['llms.txt', index]]) {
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
}

// The trials are an answer key, kept in a private repository: no run of their words is docs. CI has no checkout of it.
const trials = process.env.LEVEE_TRIALS ?? path.join(os.homedir(), 'levee-trials/repo/trials');
if (fs.existsSync(trials)) {
	for (const file of fs.readdirSync(trials).filter((f) => f.endsWith('.md'))) {
		const trial = fs.readFileSync(path.join(trials, file), 'utf8');
		// What the tool ships (dotnet levee docs) is the pages' own markdown.
		for (const [name, text] of [['llms.txt', index], ...published.map(({ source }) => [source, read(source)])]) {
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
console.log(`check-llms: llms.txt links ${urls.length} pages, ${ruleList.length} rules.`);
