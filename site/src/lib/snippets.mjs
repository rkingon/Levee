// A page's code is compiled code: named regions of docs/Examples (C#, a web's Razor and its TypeScript), pulled into the
// page wherever it says `<!-- snippet: name -->`. The page keeps a copy between that and `<!-- end-snippet -->`, so it reads whole on GitHub and in
// `dotnet levee explain`; `npm run snippets` refreshes the copies, `npm test` fails on a stale one, and the site's build
// always reads the source.
import fs from 'node:fs';
import path from 'node:path';
import { read, root } from './source.mjs';

export const examples = 'docs/Examples';

// `// begin-snippet: name` in C# and TypeScript, `@* begin-snippet: name *@` in Razor.
const begin = /^\s*(?:\/\/|@\*) begin-snippet: ([a-z0-9-]+)(?: \*@)?\s*$/;
const end = /^\s*(?:\/\/|@\*) end-snippet(?: \*@)?\s*$/;

/** The fence each example's language is shown in. */
const languages = { '.cs': 'csharp', '.razor': 'razor', '.ts': 'ts' };

// What a build writes or copies in (a web's packages, Levee's runtime in ui/.levee, Vite's output) is no example's.
const skipped = (name) => ['bin', 'obj', 'node_modules', 'wwwroot'].includes(name) || name.startsWith('.');

function files(dir) {
	return fs
		.readdirSync(path.join(root, dir), { withFileTypes: true })
		.flatMap((e) =>
			e.isDirectory() ? (skipped(e.name) ? [] : files(`${dir}/${e.name}`)) : path.extname(e.name) in languages ? [`${dir}/${e.name}`] : [],
		);
}

function dedent(lines) {
	const indent = Math.min(...lines.filter((l) => l.trim()).map((l) => /^ */.exec(l)[0].length));
	return lines.map((l) => l.slice(indent)).join('\n');
}

/** The projects the solution builds, by path: an example outside them is compiled by nothing. */
export const built = (slnx = fs.readFileSync(path.join(root, 'Levee.slnx'), 'utf8')) => new Set([...slnx.matchAll(/Path="([^"]+\.csproj)"/g)].map((m) => m[1]));

/**
 * Why a snippet's file can't be shown as right: it's in no project the solution builds. A wrong shape is a file of
 * docs/Examples/Wrong, compiled by its own test instead.
 */
export function unbuilt(file, projects = built(), exists = (p) => fs.existsSync(path.join(root, p))) {
	if (path.posix.dirname(file) === `${examples}/Wrong`) return undefined;
	for (let dir = path.posix.dirname(file); dir.startsWith(examples); dir = path.posix.dirname(dir)) {
		const project = `${dir}/${path.posix.basename(dir)}.csproj`;
		if (exists(project)) return projects.has(project) ? undefined : `${file} is in ${project}, which Levee.slnx doesn't build.`;
	}
	return `${file} is in no project, so nothing compiles it: put it in an example project of its role, or a wrong shape in ${examples}/Wrong.`;
}

/**
 * One file's snippets, added to `found` by name. A snippet may hold others (a whole method, and each step of it a page
 * shows apart), and its copy leaves their markers out.
 */
export function regions(file, text, found = new Map(), projects = built()) {
	const lines = text.split('\n');
	const open = [];
	lines.forEach((line, i) => {
		const named = begin.exec(line);
		if (named) {
			const taken = found.get(named[1])?.file ?? (open.some((o) => o.name === named[1]) ? file : undefined);
			if (taken) throw new Error(`${file}:${i + 1}: snippet ${named[1]} is also in ${taken}.`);
			open.push({ name: named[1], from: i + 1 });
		} else if (end.test(line)) {
			const closed = open.pop();
			if (!closed) throw new Error(`${file}:${i + 1}: end-snippet with no snippet open.`);
			const outside = unbuilt(file, projects);
			if (outside) throw new Error(`Snippet ${closed.name}: ${outside}`);
			const code = lines.slice(closed.from, i).filter((l) => !begin.test(l) && !end.test(l));
			found.set(closed.name, { file, code: dedent(code), language: languages[path.extname(file)] });
		}
	});
	if (open.length) throw new Error(`${file}: snippet ${open[0].name} never ends.`);
	return found;
}

/** Every snippet in docs/Examples, by name: its code and the file it's in. */
export function snippets() {
	const found = new Map();
	const projects = built();
	for (const file of files(examples)) regions(file, read(file), found, projects);
	return found;
}

const marker = /^<!-- snippet: ([a-z0-9-]+) -->$/;
const closing = '<!-- end-snippet -->';

export const block = (code, language = 'csharp') => '```' + language + '\n' + code + '\n```';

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
		const code = block(snippet.code, snippet.language);
		out.push(...(strip ? [code] : [`<!-- snippet: ${named[1]} -->`, code, closing]));
	}
	return out.join('\n');
}

/** Each snippet a markdown file names. */
export const named = (markdown) => [...markdown.matchAll(/^<!-- snippet: ([a-z0-9-]+) -->$/gm)].map((m) => m[1]);

/** C# fenced on a page but not pulled from a snippet: code no build has compiled. */
export function uncompiled(markdown) {
	const lines = markdown.split('\n');
	const found = [];
	let fenced = false;
	lines.forEach((line, i) => {
		if (!/^\s*```/.test(line)) return;
		if (!fenced && /^\s*```(csharp|cs|c#)\b/i.test(line) && !/^<!-- snippet: [a-z0-9-]+ -->$/.test(lines[i - 1] ?? '')) found.push(i + 1);
		fenced = !fenced;
	});
	return found;
}
