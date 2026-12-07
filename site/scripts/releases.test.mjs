import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { build, check, compare, parse, patch, patchable, releases } from './releases.mjs';

const repo = fileURLToPath(new URL('../../', import.meta.url));
const site = fileURLToPath(new URL('../', import.meta.url));
const tag = (name, sha = 'a'.repeat(40)) => ({ tag: name, sha });
const run = (name, sha = 'a'.repeat(40), conclusion = 'success') => ({ head_branch: name, head_sha: sha, conclusion });

test('a tag is a release only once Publish succeeded on its commit', () => {
	const tags = [tag('v0.0.1-alpha.5'), tag('v0.0.1-alpha.6', 'b'.repeat(40)), tag('v0.0.1-alpha.7'), tag('v0.0.1-alpha.8')];
	const runs = [
		run('v0.0.1-alpha.5'),
		// Moved since: the run published another commit.
		run('v0.0.1-alpha.6', 'c'.repeat(40)),
		run('v0.0.1-alpha.7', 'a'.repeat(40), 'failure'),
		// alpha.8's run is still going, or never ran.
	];

	assert.deepEqual(releases(tags, runs), [{ tag: 'v0.0.1-alpha.5', version: '0.0.1-alpha.5' }]);
});

test('since KeyBump publishes, a GitHub release on the tag commit is a release; a draft, or one on another commit, is not', () => {
	const [b, c, d] = ['b', 'c', 'd'].map((x) => x.repeat(40));
	const tags = [tag('v0.9.0'), tag('v0.9.1', b), tag('v0.9.2', c), tag('v0.8.0', d)];
	const runs = [run('v0.9.0'), run('main', b), run('v0.8.0', 'e'.repeat(40))];
	const githubReleases = [
		{ tag_name: 'v0.9.1', target_commitish: b, draft: false },
		{ tag_name: 'v0.9.2', target_commitish: c, draft: true },
		// The tag moved since both its run and its release: neither vouches for the commit it names now.
		{ tag_name: 'v0.8.0', target_commitish: 'e'.repeat(40), draft: false },
	];

	assert.deepEqual(releases(tags, runs, githubReleases).map((r) => r.tag), ['v0.9.1', 'v0.9.0']);
});

test('releases are newest first by SemVer, not by tag order', () => {
	const names = ['v0.0.1-alpha.4.2', 'v0.0.1-alpha.10', 'v0.0.1-alpha.5', 'v0.0.1', 'v0.0.1-alpha.beta', 'v0.0.1-alpha'];

	assert.deepEqual(
		releases(names.map((n) => tag(n)), names.map((n) => run(n))).map((r) => r.version),
		['0.0.1', '0.0.1-alpha.beta', '0.0.1-alpha.10', '0.0.1-alpha.5', '0.0.1-alpha.4.2', '0.0.1-alpha'],
	);
});

test('SemVer: build metadata is no precedence, numbers keep their precision, and a malformed tag fails', () => {
	assert.equal(parse('1.0.0+build.5').name, '1.0.0');
	assert.equal(compare(parse('1.0.0+a'), parse('1.0.0+b')), 0);
	assert.equal(compare(parse('1.0.0-alpha.9007199254740993'), parse('1.0.0-alpha.9007199254740992')), 1);
	assert.equal(compare(parse('9007199254740993.0.0'), parse('9007199254740992.0.0')), 1);
	for (const bad of ['1.0.0-', '1.0.0-alpha..1', '1.0.0-alpha.', '01.0.0', '1.0.0-01', '1.0.0+']) assert.equal(parse(bad), undefined, bad);
	assert.throws(() => releases([tag('v1.0.0-alpha..1')], []), /no SemVer version/);
	assert.throws(() => releases([tag('v1.0.0+a'), tag('v1.0.0+b', 'b'.repeat(40))], [run('v1.0.0+a'), run('v1.0.0+b', 'b'.repeat(40))]), /both 1\.0\.0/);
});

const tags = execFileSync('git', ['tag', '--list', 'v*'], { cwd: repo, encoding: 'utf8' }).split('\n').filter(Boolean);
const legacy = tags.filter((t) => {
	try {
		return !execFileSync('git', ['show', `${t}:site/src/lib/source.mjs`], { cwd: repo, encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] }).includes('LEVEE_DOCS_BASE');
	} catch {
		return false;
	}
});

test('every released site from before alpha.5 takes its patches', { skip: legacy.length === 0 && 'no tags fetched' }, () => {
	for (const name of legacy) {
		const base = `/Levee/v/${name.slice(1)}/`;
		const patched = patch(patchable(repo, name), { tag: name, base });
		assert.ok(patched.get('site/src/lib/source.mjs').includes(`export const base = '${base}';`), name);
		const llms = patched.get('site/src/lib/llms.mjs');
		// Its llms files name the tag it's built as, not whichever tag on its commit git describes.
		if (llms) assert.ok(llms.includes(`'--match', '${name}'`) && !llms.includes('which can be ahead'), name);
		for (const [file, text] of patched) {
			if (file.endsWith('.md')) assert.doesNotMatch(text.replaceAll(`https://rkingon.github.io${base}`, ''), /https:\/\/rkingon\.github\.io\/Levee\/(?!v\/)/, `${name} ${file}`);
		}
	}
});

test("an archived README's llms-full.txt link reads its own tree", { skip: !tags.includes('v0.0.1-alpha.4.2') && 'no tags fetched' }, () => {
	const readme = patch(patchable(repo, 'v0.0.1-alpha.4.2'), { tag: 'v0.0.1-alpha.4.2', base: '/Levee/v/0.0.1-alpha.4.2/' }).get('README.md');

	assert.match(readme, /\[llms-full\.txt\]\(https:\/\/rkingon\.github\.io\/Levee\/v\/0\.0\.1-alpha\.4\.2\/llms-full\.txt\)/);
});

test('a link to the site outside its tree fails the check, in HTML and in markdown', () => {
	const base = '/Levee/v/0.0.1-alpha.4/';
	const tree = new Map([
		['overview/index.html', '<a href="/Levee/v/0.0.1-alpha.4/jobs/">in</a> <a href="https://rkingon.github.io/Levee/llms-full.txt">root</a> <a href="/Levee/jobs/">root</a>'],
		[
			'llms-full.txt',
			'# Levee\n\nVersion: 0.0.1-alpha.4. Built.\n\nRead [it](https://rkingon.github.io/Levee/llms-full.txt), <https://rkingon.github.io/Levee/v/0.0.1-alpha.3/> and [in](https://rkingon.github.io/Levee/v/0.0.1-alpha.4/jobs/); `https://rkingon.github.io/Levee/v/<version>/` is code.\n\n```\nhttps://rkingon.github.io/Levee/rules/levee004/\n```\n',
		],
	]);

	assert.deepEqual(check(tree, { version: '0.0.1-alpha.4', base }), [
		`overview/index.html links /Levee/llms-full.txt, outside ${base}`,
		`overview/index.html links /Levee/jobs/, outside ${base}`,
		`llms-full.txt links /Levee/llms-full.txt, outside ${base}`,
		`llms-full.txt links /Levee/v/0.0.1-alpha.3/, outside ${base}`,
	]);
	assert.deepEqual(check(new Map([['llms-full.txt', 'Version: 0.0.1-alpha.4.1. Built.']]), { version: '0.0.1-alpha.4', base }), [
		"llms-full.txt doesn't name 0.0.1-alpha.4",
	]);
	assert.deepEqual(check(new Map([['index.html', '<a href="/Levee/v/0.0.1-alpha.4/">old</a>']]), { version: '0.0.1-alpha.5', base: '/Levee/' }), [
		'index.html links /Levee/v/0.0.1-alpha.4/, outside /Levee/',
	]);
});

test("the site's own build names the tag it's given", () => {
	const named = execFileSync('node', ['--input-type=module', '-e', "const l = await import('./src/lib/llms.mjs'); console.log(l.version, l.tagged, l.tag)"], {
		cwd: site,
		encoding: 'utf8',
		env: { ...process.env, LEVEE_DOCS_TAG: 'v9.9.9+meta' },
	});

	assert.equal(named.trim(), '9.9.9 true v9.9.9+meta');
});

test("a tag that can't be checked out leaves no directory behind", () => {
	const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'levee-docs-test-'));
	try {
		assert.throws(() => build({ repo, tag: 'v0.0.0-none', version: '0.0.0-none', base: '/Levee/v/0.0.0-none/', out: path.join(tmp, 'out'), tmp, run: () => {} }));
		assert.deepEqual(fs.readdirSync(tmp), []);
	} finally {
		fs.rmSync(tmp, { recursive: true, force: true });
	}
});
