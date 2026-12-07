// What the deploy publishes: the latest release's docs at the root, and every release's at /v/<version>/, each built from
// its own tag by that tag's own site, so a version's pages and llms.txt are the ones it shipped and the pinned tool's
// links find them. A release is a tag Publish succeeded on, or one with its GitHub release (releases.mjs). `npm run
// build` checks the checkout; this builds the tags.
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { build, check, githubReleases, publishRuns, read, releases, root } from './releases.mjs';

const repo = fileURLToPath(new URL('../../', import.meta.url));
const dist = fileURLToPath(new URL('../dist/', import.meta.url));
const git = (...args) => execFileSync('git', args, { cwd: repo, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] }).trim();

const hasSite = (tag) => {
	try {
		git('cat-file', '-e', `${tag}:site/package.json`);
		return true;
	} catch {
		return false;
	}
};

const tags = git('tag', '--list', 'v*').split('\n').filter(Boolean).map((tag) => ({ tag, sha: git('rev-parse', `${tag}^{commit}`) }));
// 0.0.1-alpha.1 shipped before the site did.
const published = releases(tags, await publishRuns(), await githubReleases()).filter(({ tag }) => hasSite(tag));
if (published.length === 0) throw new Error('No published release tag has a site: fetch the tags (git fetch --tags).');

fs.rmSync(dist, { recursive: true, force: true });
const built = [{ ...published[0], base: root }, ...published.map((release) => ({ ...release, base: `${root}v/${release.version}/` }))];
for (const { tag, version, base } of built) {
	console.log(`versions: ${version} at ${base}`);
	build({ repo, tag, version, base, out: path.join(dist, base.slice(root.length)) });
}
const failures = built.flatMap(({ version, base }) =>
	check(read(path.join(dist, base.slice(root.length)), { without: base === root ? 'v' : undefined }), { version, base }).map(
		(f) => `${version} at ${base}: ${f}`,
	),
);
const unpublished = tags.filter(({ tag }) => !published.some((r) => r.tag === tag) && hasSite(tag)).map(({ tag }) => tag);
if (unpublished.length) console.log(`versions: neither a successful Publish run nor a GitHub release for ${unpublished.join(', ')}, so no tree.`);
if (failures.length) {
	console.error(failures.map((f) => `versions: ${f}`).join('\n'));
	process.exit(1);
}
console.log(`versions: ${published[0].version} at ${root}, and ${published.map((r) => r.version).join(', ')} each at ${root}v/<version>/.`);
