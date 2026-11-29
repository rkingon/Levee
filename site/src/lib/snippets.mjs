// A page's code is compiled code: named regions of docs/Examples, pulled into the page wherever it says
// `<!-- snippet: name -->`. The page keeps a copy between that and `<!-- end-snippet -->`, so it reads whole on GitHub and in
// `dotnet levee explain`; `npm run snippets` refreshes the copies, `npm test` fails on a stale one, and the site's build
// always reads the source.
import fs from 'node:fs';
import path from 'node:path';
import { root } from './source.mjs';

export const examples = 'docs/Examples';

const begin = /^\s*\/\/ begin-snippet: ([a-z0-9-]+)\s*$/;
const end = /^\s*\/\/ end-snippet\s*$/;

function files(dir) {
	return fs
		.readdirSync(path.join(root, dir), { withFileTypes: true })
		.flatMap((e) => (e.isDirectory() ? (['bin', 'obj'].includes(e.name) ? [] : files(`${dir}/${e.name}`)) : e.name.endsWith('.cs') ? [`${dir}/${e.name}`] : []));
}

function dedent(lines) {
	const indent = Math.min(...lines.filter((l) => l.trim()).map((l) => /^ */.exec(l)[0].length));
	return lines.map((l) => l.slice(indent)).join('\n');
}

/** Every snippet in docs/Examples, by name: its code and the file it's in. */
export function snippets() {
	const found = new Map();
	for (const file of files(examples)) {
		const lines = fs.readFileSync(path.join(root, file), 'utf8').split(/\r?\n/);
		let open;
		lines.forEach((line, i) => {
			const named = begin.exec(line);
			if (named) {
				if (open) throw new Error(`${file}:${i + 1}: snippet ${named[1]} begins inside ${open.name}.`);
				if (found.has(named[1])) throw new Error(`${file}:${i + 1}: snippet ${named[1]} is also in ${found.get(named[1]).file}.`);
				open = { name: named[1], from: i + 1 };
			} else if (end.test(line)) {
				if (!open) throw new Error(`${file}:${i + 1}: end-snippet with no snippet open.`);
				found.set(open.name, { file, code: dedent(lines.slice(open.from, i)) });
				open = undefined;
			}
		});
		if (open) throw new Error(`${file}: snippet ${open.name} never ends.`);
	}
	return found;
}

const marker = /^<!-- snippet: ([a-z0-9-]+) -->$/;
const closing = '<!-- end-snippet -->';

export const block = (code) => '```csharp\n' + code + '\n```';

/**
 * The markdown with each snippet's copy made the source's. `strip` drops the markers too, for the site. A page naming a
 * snippet that doesn't exist fails, wherever it's read.
 */
export function expand(markdown, source, all = snippets(), { strip = false } = {}) {
	const lines = markdown.split('\n');
	const out = [];
	for (let i = 0; i < lines.length; i++) {
		const named = marker.exec(lines[i]);
		if (!named) {
			out.push(lines[i]);
			continue;
		}
		const snippet = all.get(named[1]);
		if (!snippet) throw new Error(`${source}:${i + 1} names the snippet ${named[1]}, which no file in ${examples} has.`);
		// The copy already there, if any, is replaced whole.
		const next = lines.findIndex((l, j) => j > i && (l === closing || marker.test(l)));
		if (next >= 0 && lines[next] === closing) i = next;
		out.push(...(strip ? [block(snippet.code)] : [`<!-- snippet: ${named[1]} -->`, block(snippet.code), closing]));
	}
	return out.join('\n');
}

/** Each snippet a markdown file names. */
export const named = (markdown) => [...markdown.matchAll(/^<!-- snippet: ([a-z0-9-]+) -->$/gm)].map((m) => m[1]);
