import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export const repo = 'https://github.com/rkingon/Levee';
export const site = 'https://rkingon.github.io';
// The deploy builds each release from its tag at /v/<version>/ (scripts/versions.mjs); a build given no base is the root.
export const base = process.env.LEVEE_DOCS_BASE ?? '/Levee/';
export const origin = site + base;
export const versions = `${site}/Levee/v/`;

// A page's link to the site reads its own tree, as its relative links do: a release's docs never send a reader to another's.
export const ownTree = (line, to) => line.replace(/https:\/\/rkingon\.github\.io\/Levee\/(?!v\/)/g, to);
export const description = 'The .NET framework that keeps your AI in check.';
export const root = fileURLToPath(new URL('../../../', import.meta.url));
export const read = (relative) => fs.readFileSync(path.join(root, relative), 'utf8');

// Every page the site publishes from the repository, beside the rules: what's built, and what the llms check holds the
// sidebar and the llms files to, so a page neither lists is caught rather than agreed on.
export function pages() {
	return [
		{ source: 'README.md', slug: 'overview', title: 'Overview' },
		...fs.readdirSync(path.join(root, 'docs'))
			.filter((file) => file.endsWith('.md') && file !== 'rules.md')
			.map((file) => ({
				source: `docs/${file}`,
				slug: file === 'README.md' ? 'docs' : path.basename(file, '.md'),
				title: file === 'README.md' ? 'Documentation' : undefined,
				description: file === 'README.md' ? 'The index of these pages.' : undefined,
			})),
	];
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

export function rules() {
	const sections = [];
	let current = { lines: [] };
	let fenced = false;
	for (const line of read('docs/rules.md').split(/\r?\n/)) {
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
	return { intro, list: sections.map(({ lines, ...rule }) => ({ ...rule, body: lines.join('\n').trim() })) };
}

// The landing example should change whenever the compiler's instructions do.
export function saveChangesDiagnostic(source) {
	const descriptor = /DiagnosticDescriptor Transaction = Rule\(\s*"(LEVEE004)",\s*"[^"]+",\s*"([^"]+)"/.exec(source);
	const format = /new\(id, title, \$"([^"]+)"/.exec(source);
	if (!descriptor || !format) throw new Error('Cannot read the transaction diagnostic from Descriptors.cs');
	return format[1].replace('{message}', descriptor[2].replace('{0}', 'DbContext.SaveChanges')).replace('{id}', descriptor[1]);
}
