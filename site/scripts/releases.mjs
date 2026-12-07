// What versions.mjs builds and checks, apart from running it, so each decision has a test (releases.test.mjs).
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { mapProse, ownTree, site } from '../src/lib/source.mjs';

export const root = '/Levee/';

// SemVer 2.0.0's own grammar: no empty or zero-padded identifier, and build metadata after a '+'.
const id = '(?:0|[1-9]\\d*|\\d*[a-zA-Z-][0-9a-zA-Z-]*)';
const grammar = new RegExp(
	`^(0|[1-9]\\d*)\\.(0|[1-9]\\d*)\\.(0|[1-9]\\d*)(?:-(${id}(?:\\.${id})*))?(?:\\+[0-9a-zA-Z-]+(?:\\.[0-9a-zA-Z-]+)*)?$`,
);

/** A version's precedence, and its name without build metadata, which is what NuGet and the tool call it. */
export function parse(version) {
	const match = grammar.exec(version);
	if (!match) return undefined;
	return { name: version.split('+')[0], core: match.slice(1, 4).map(BigInt), pre: match[4]?.split('.') ?? [] };
}

const numeric = (identifier) => /^\d+$/.test(identifier);
const sign = (a, b) => (a < b ? -1 : a > b ? 1 : 0);

// SemVer's precedence, so a fix release tagged after the next alpha doesn't take the root from it.
export function compare(a, b) {
	for (let i = 0; i < 3; i++) if (a.core[i] !== b.core[i]) return sign(a.core[i], b.core[i]);
	if (!a.pre.length || !b.pre.length) return sign(!a.pre.length, !b.pre.length);
	for (let i = 0; i < Math.min(a.pre.length, b.pre.length); i++) {
		const [p, q] = [a.pre[i], b.pre[i]];
		if (p === q) continue;
		if (numeric(p) && numeric(q)) return sign(BigInt(p), BigInt(q));
		if (numeric(p) !== numeric(q)) return numeric(p) ? -1 : 1;
		return sign(p, q);
	}
	return sign(a.pre.length, b.pre.length);
}

/**
 * The tags whose packages are on NuGet, newest first, so one whose Publish failed or hasn't finished never takes the root,
 * whatever deploy runs next. Through 0.9.0 a pushed tag ran Publish, and a tag is a release once that succeeded on its
 * commit; since, Publish (KeyBump) pushes the packages first and only then makes the tag with its GitHub release, on the
 * release's commit, so a published (not draft) GitHub release made on the tag's own commit is one.
 */
export function releases(tags, runs, githubReleases = []) {
	const published = new Set(runs.filter((r) => r.conclusion === 'success').map((r) => `${r.head_branch} ${r.head_sha}`));
	const released = new Set(githubReleases.filter((r) => !r.draft).map((r) => `${r.tag_name} ${r.target_commitish}`));
	const named = new Map();
	for (const { tag, sha } of tags) {
		const version = parse(tag.slice(1));
		if (!version) throw new Error(`${tag} is a release tag (publish.yml publishes v*) but no SemVer version.`);
		if (!published.has(`${tag} ${sha}`) && !released.has(`${tag} ${sha}`)) continue;
		if (named.has(version.name)) throw new Error(`${tag} and ${named.get(version.name).tag} are both ${version.name}.`);
		named.set(version.name, { tag, sha, version });
	}
	return [...named.values()].sort((a, b) => compare(b.version, a.version)).map(({ tag, version }) => ({ tag, version: version.name }));
}

/** Publish's successful runs, from GitHub's API: unauthenticated for a public repository, the workflow's token in CI. */
export const publishRuns = (options) =>
	pages('actions/workflows/publish.yml/runs?status=success', "Publish's runs", (body) => body.workflow_runs, options);

/** The repository's GitHub releases, which Publish makes only once a release's packages are pushed. */
export const githubReleases = (options) => pages('releases?', 'the GitHub releases', (body) => body, options);

async function pages(query, what, items, { repository = process.env.GITHUB_REPOSITORY ?? 'rkingon/Levee', token = process.env.GITHUB_TOKEN } = {}) {
	const all = [];
	for (let page = 1; ; page++) {
		const url = `https://api.github.com/repos/${repository}/${query}&per_page=100&page=${page}`;
		const response = await fetch(url, {
			headers: { accept: 'application/vnd.github+json', 'user-agent': 'levee-docs-build', ...(token && { authorization: `Bearer ${token}` }) },
		});
		if (!response.ok) throw new Error(`GitHub answered ${response.status} for ${what}, so which tags published is unknown: ${await response.text()}`);
		const batch = items(await response.json());
		all.push(...batch);
		if (batch.length < 100) return all;
	}
}

function replace(text, file, from, to) {
	if (!text.includes(from)) throw new Error(`${file} no longer has the line its patch replaces: ${from}`);
	return text.replace(from, to);
}

/**
 * A tag's site from before alpha.5, set as alpha.5's sets itself: its base, the version its llms files name (a commit two
 * tags share describes as either), their header, and its own links to the site, which it left at the root. Each patch
 * replaces exactly a line it expects, and fails if the line is gone. `files` maps a path in the tag to its text.
 */
export function patch(files, { tag, base }) {
	const source = 'site/src/lib/source.mjs';
	if (files.get(source).includes('LEVEE_DOCS_BASE')) return new Map();
	const patched = new Map([[source, replace(files.get(source), source, "export const base = '/Levee/';", `export const base = '${base}';`)]]);
	const llms = 'site/src/lib/llms.mjs';
	if (files.has(llms)) {
		let text = files.get(llms);
		text = replace(text, llms, "'--match', 'v*'", `'--match', '${tag}'`);
		text = replace(text, llms, 'These docs build from \\`main\\`, which can be ahead of the latest release.', "These docs are this release's, built from its tag.");
		patched.set(llms, text);
	}
	const origin = site + base;
	for (const [file, text] of files) {
		if (file === 'README.md' || /^docs\/[^/]+\.md$/.test(file)) {
			const relinked = mapProse(text, (line) => ownTree(line, origin));
			if (relinked !== text) patched.set(file, relinked);
		}
	}
	return patched;
}

const git = (cwd, ...args) => execFileSync('git', args, { cwd, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] }).trim();

/** The files `patch` reads, from a tag. */
export function patchable(repo, tag) {
	const listed = git(repo, 'ls-tree', '-r', '--name-only', tag, '--', 'README.md', 'docs', 'site/src/lib').split('\n');
	return new Map(listed.filter((f) => f.endsWith('.md') || f.endsWith('.mjs')).map((f) => [f, git(repo, 'show', `${tag}:${f}`)]));
}

/** Builds one tag's site, from a worktree of it, into `out`. */
export function build({ repo, tag, version, base, out, tmp = os.tmpdir(), run = defaultRun }) {
	const dir = fs.mkdtempSync(path.join(tmp, `levee-docs-${version}-`));
	try {
		git(repo, 'worktree', 'add', '--detach', dir, tag);
		try {
			for (const [file, text] of patch(patchable(repo, tag), { tag, base })) fs.writeFileSync(path.join(dir, file), text);
			const cwd = path.join(dir, 'site');
			run('npm', ['ci', '--no-audit', '--no-fund', '--loglevel=error'], { cwd });
			run('npm', ['run', 'build', '--silent'], { cwd, env: { ...process.env, LEVEE_DOCS_BASE: base, LEVEE_DOCS_TAG: tag } });
			fs.cpSync(path.join(cwd, 'dist'), out, { recursive: true });
		} finally {
			git(repo, 'worktree', 'remove', '--force', dir);
		}
	} finally {
		fs.rmSync(dir, { recursive: true, force: true });
	}
}

function defaultRun(command, args, options) {
	execFileSync(command, args, { stdio: ['ignore', 'inherit', 'inherit'], ...options });
}

/** The tree a path on the site is in. */
const treeOf = (link) => /^\/Levee\/v\/[^/]+\//.exec(link)?.[0] ?? root;

const sameSite = new RegExp(`${site.replaceAll('.', '\\.')}(/Levee/[^\\s)>"'\`]*)`, 'g');

// Markdown without its code: what's a link there is what a reader follows.
function withoutFences(markdown) {
	let fenced = false;
	return markdown
		.split('\n')
		.filter((line) => {
			if (/^\s*```/.test(line)) fenced = !fenced;
			return !fenced && !/^\s*```/.test(line);
		})
		.map((line) => line.replace(/`[^`]*`/g, ''))
		.join('\n');
}

/**
 * What's wrong with a built tree: a link to the site, in its HTML or its markdown, that leaves the tree sends a reader of
 * one version to another's pages; an llms-full.txt that names another version says so of the wrong docs.
 */
export function check(tree, { version, base }) {
	const failures = [];
	const leaves = (file, link) => {
		if (treeOf(link) !== base) failures.push(`${file} links ${link}, outside ${base}`);
	};
	for (const [file, text] of tree) {
		if (file.endsWith('.html')) {
			for (const [, link] of text.matchAll(/(?:href|src)="(?:https:\/\/rkingon\.github\.io)?(\/Levee\/[^"]*)"/g)) leaves(file, link);
		} else if (file.endsWith('.txt') || file.endsWith('.md')) {
			const body = withoutFences(text);
			for (const [, link] of body.matchAll(sameSite)) leaves(file, link);
			for (const [, link] of body.matchAll(/\]\((\/Levee\/[^)\s]*)\)/g)) leaves(file, link);
		}
	}
	const full = tree.get('llms-full.txt');
	if (full !== undefined && !full.includes(`\nVersion: ${version}. `)) failures.push(`llms-full.txt doesn't name ${version}`);
	return failures;
}

/** A built tree's text files, by their path in it; the root's, without the versions' trees inside it. */
export function read(dir, { without } = {}) {
	return new Map(
		fs
			.readdirSync(dir, { withFileTypes: true, recursive: true })
			.filter((e) => e.isFile() && /\.(html|txt|md)$/.test(e.name))
			.map((e) => path.relative(dir, path.join(e.parentPath, e.name)))
			.filter((file) => !without || !file.startsWith(without + path.sep))
			.map((file) => [file, fs.readFileSync(path.join(dir, file), 'utf8')]),
	);
}
