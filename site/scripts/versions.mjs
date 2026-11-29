// What the deploy publishes: the latest release's docs at the root, and every release's at /v/<version>/, each built from
// its own tag by that tag's own site, so a version's pages and llms files are the ones it shipped and the pinned tool's
// links find them. `npm run build` checks the checkout; this builds the tags.
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const repo = fileURLToPath(new URL('../../', import.meta.url));
const dist = fileURLToPath(new URL('../dist/', import.meta.url));
const site = 'https://rkingon.github.io';
const root = '/Levee/';

const git = (...args) => execFileSync('git', args, { cwd: repo, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] }).trim();
const run = (command, args, options) => execFileSync(command, args, { stdio: ['ignore', 'inherit', 'inherit'], ...options });

const semver = /^(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?$/;

// SemVer's precedence, so a fix release tagged after the next alpha doesn't take the root from it.
function compare(a, b) {
	const [, ...x] = semver.exec(a);
	const [, ...y] = semver.exec(b);
	for (let i = 0; i < 3; i++) if (Number(x[i]) !== Number(y[i])) return Number(x[i]) - Number(y[i]);
	if (!x[3] || !y[3]) return (x[3] ? -1 : 0) - (y[3] ? -1 : 0);
	const p = x[3].split('.');
	const q = y[3].split('.');
	for (let i = 0; i < Math.min(p.length, q.length); i++) {
		const [m, n] = [/^\d+$/.test(p[i]), /^\d+$/.test(q[i])];
		if (m && n && Number(p[i]) !== Number(q[i])) return Number(p[i]) - Number(q[i]);
		if (m !== n) return m ? -1 : 1;
		if (!m && p[i] !== q[i]) return p[i] < q[i] ? -1 : 1;
	}
	return p.length - q.length;
}

const hasSite = (tag) => {
	try {
		git('cat-file', '-e', `${tag}:site/package.json`);
		return true;
	} catch {
		return false;
	}
};

const tags = git('tag', '--list', 'v*').split('\n').filter(Boolean);
for (const tag of tags) if (!semver.test(tag.slice(1))) throw new Error(`${tag} is a release tag (publish.yml publishes it) but no version.`);
// 0.0.1-alpha.1 shipped before the site did.
const releases = tags.filter(hasSite).map((tag) => tag.slice(1)).sort((a, b) => compare(b, a));
if (releases.length === 0) throw new Error('No release tag has a site: fetch the tags (git fetch --tags).');

function replace(file, from, to) {
	const text = fs.readFileSync(file, 'utf8');
	if (!text.includes(from)) throw new Error(`${path.basename(file)} no longer has the line its patch replaces: ${from}`);
	fs.writeFileSync(file, text.replace(from, to));
}

// A tag's site from before alpha.5 named its base as a constant and said its docs built from main, so each is set as
// alpha.5's site sets it, by replacing exactly that line.
function patch(dir, base) {
	const source = path.join(dir, 'site/src/lib/source.mjs');
	if (fs.readFileSync(source, 'utf8').includes('LEVEE_DOCS_BASE')) return;
	replace(source, "export const base = '/Levee/';", `export const base = '${base}';`);
	const llms = path.join(dir, 'site/src/lib/llms.mjs');
	if (fs.existsSync(llms)) {
		replace(llms, 'These docs build from \\`main\\`, which can be ahead of the latest release.', "These docs are this release's, built from its tag.");
	}
}

function build(version, base) {
	const dir = fs.mkdtempSync(path.join(os.tmpdir(), `levee-docs-${version}-`));
	git('worktree', 'add', '--detach', dir, `v${version}`);
	try {
		patch(dir, base);
		const cwd = path.join(dir, 'site');
		run('npm', ['ci', '--no-audit', '--no-fund', '--loglevel=error'], { cwd });
		run('npm', ['run', 'build', '--silent'], { cwd, env: { ...process.env, LEVEE_DOCS_BASE: base } });
		fs.cpSync(path.join(cwd, 'dist'), path.join(dist, base.slice(root.length)), { recursive: true });
	} finally {
		git('worktree', 'remove', '--force', dir);
	}
}

const files = (dir) =>
	fs.readdirSync(dir, { withFileTypes: true, recursive: true }).filter((e) => e.isFile()).map((e) => path.join(e.parentPath, e.name));

// A tree that links outside itself sends a reader of one version to another's pages.
function check(version, base) {
	const failures = [];
	const tree = path.join(dist, base.slice(root.length));
	for (const file of files(tree).filter((f) => f.endsWith('.html'))) {
		for (const [, link] of fs.readFileSync(file, 'utf8').matchAll(/(?:href|src)="(\/Levee\/[^"]*)"/g)) {
			if (!link.startsWith(base)) failures.push(`${path.relative(dist, file)} links ${link}, outside ${base}`);
		}
	}
	const full = path.join(tree, 'llms-full.txt');
	if (fs.existsSync(full)) {
		const text = fs.readFileSync(full, 'utf8');
		if (!text.includes(`\nVersion: ${version}. `)) failures.push(`${path.relative(dist, full)} doesn't name ${version}`);
		for (const [, url] of text.matchAll(/^URL: (\S+)$/gm)) {
			if (!url.startsWith(site + base)) failures.push(`${path.relative(dist, full)} has a page at ${url}, outside ${base}`);
		}
	}
	return failures;
}

fs.rmSync(dist, { recursive: true, force: true });
const built = [[releases[0], root], ...releases.map((version) => [version, `${root}v/${version}/`])];
for (const [version, base] of built) {
	console.log(`versions: ${version} at ${base}`);
	build(version, base);
}
const failures = built.flatMap(([version, base]) => check(version, base));
if (failures.length) {
	console.error(failures.map((f) => `versions: ${f}`).join('\n'));
	process.exit(1);
}
console.log(`versions: ${releases[0]} at ${root}, and ${releases.join(', ')} each at ${root}v/<version>/.`);
