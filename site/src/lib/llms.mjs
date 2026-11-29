import { execFileSync } from 'node:child_process';
import { base, description, mapProse, origin, root, versions } from './source.mjs';
import { sidebar } from './sidebar.mjs';

const describe = (...args) => {
	try {
		const tag = execFileSync('git', ['describe', '--tags', '--match', 'v*', ...args], {
			cwd: root,
			encoding: 'utf8',
			stdio: ['ignore', 'pipe', 'ignore'],
		});
		return tag.trim().replace(/^v/, '');
	} catch {
		return undefined;
	}
};

// The deploy names the tag it builds (scripts/versions.mjs), since a commit two tags share describes as either.
const given = process.env.LEVEE_DOCS_TAG;
// A build at a tag is that release's docs; any other commit can be ahead of every release.
export const tagged = given !== undefined || describe('--exact-match') !== undefined;
// CI checks out with full history, so the latest release tag is reachable; a shallow or tagless clone has none.
export const version = given?.slice(1).split('+')[0] ?? describe('--abbrev=0') ?? 'unreleased';
export const tag = given ?? (tagged ? `v${version}` : undefined);

const head = () => {
	try {
		return execFileSync('git', ['rev-parse', 'HEAD'], { cwd: root, encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] }).trim();
	} catch {
		return undefined;
	}
};

/** The tree this build's source links read: its tag, or the commit it's built from (main's tree can lack what it names). */
export const ref = tag ?? head() ?? 'main';

/**
 * The tool pinned to a release, as `dotnet tool exec` runs it: this one's at a tag, the latest before it otherwise (never
 * `--prerelease`, which pins nothing). A clone with no tag knows no release, so keeps the placeholder.
 */
export const tool = (at = version) => (at === 'unreleased' ? 'levee.cli@<version>' : `levee.cli@${at}`);

/** A page's `levee.cli@<version>` as the version these docs are. */
export const versioned = (markdown, as = tool()) => markdown.replaceAll('levee.cli@<version>', as);

const byOrder = (a, b) =>
	(a.data.sidebar?.order ?? Infinity) - (b.data.sidebar?.order ?? Infinity) || a.id.localeCompare(b.id);

// A reader of one file has no page to resolve a relative link against.
const absolute = (markdown, url) =>
	mapProse(markdown, (line) => line.replaceAll(`](${base}`, `](${origin}`).replaceAll('](#', `](${url}#`));

/** The sidebar's groups as the llms files list them: a group inside a section (the rules) is a group of its own, in place. */
export function groups(entries) {
	const byId = new Map(entries.map((entry) => [entry.id, entry]));
	const page = (entry) => {
		const url = `${origin}${entry.id}/`;
		return { title: entry.data.title, description: entry.data.description, url, markdown: absolute(entry.body.trim(), url) };
	};
	const named = (id) => {
		const entry = byId.get(id);
		if (!entry) throw new Error(`The sidebar names "${id}", which has no page.`);
		return entry;
	};
	const generated = (dir) => entries.filter((e) => e.id === dir || e.id.startsWith(dir + '/')).sort(byOrder);
	return sidebar.flatMap(({ label, items }) => {
		const flat = [];
		for (const item of items) {
			if (typeof item === 'string') {
				if (flat.at(-1)?.label !== label) flat.push({ label, pages: [] });
				flat.at(-1).pages.push(named(item));
			} else {
				flat.push({ label: item.label, pages: item.items.flatMap((i) => generated(i.autogenerate.directory)) });
			}
		}
		return flat.map(({ label, pages }) => ({ label, pages: pages.map(page) }));
	});
}

/** What llms-small.txt leaves out: the reference pages and the decisions, keeping the rules. */
export const smallWithout = ['Reference', 'Decisions'];

const releases = `Each release's are at \`${versions}<version>/\`, built from its tag.`;

const header = (title) =>
	[
		`# ${title}`,
		`> ${description}`,
		tagged
			? `Version: ${version}. These docs are ${version}'s, built from its tag. ${releases}`
			: `Version: unreleased. These docs build from a commit no release is at, so they can be ahead of the latest. ${releases}`,
	].join('\n\n');

export function index(entries) {
	const segments = [
		header('Levee'),
		`Every page below as one markdown file: [llms-full.txt](${origin}llms-full.txt). Without the reference pages and the decisions, the rules kept: [llms-small.txt](${origin}llms-small.txt).`,
		// The brief is the pinned tool's, so it's pointed at here rather than copied from whatever main says.
		'Inside an app, `dotnet levee brief` prints what to read before designing anything: each need an app meets, the shape the app\'s own version of Levee has for it and its page, then every rule\'s fix.',
	];
	for (const { label, pages } of groups(entries)) {
		const lines = pages.map(({ title, url, description }) => `- [${title}](${url})` + (description ? `: ${description}` : ''));
		segments.push(`## ${label}\n\n${lines.join('\n')}`);
	}
	return segments.join('\n\n') + '\n';
}

export function full(entries, { without = [] } = {}) {
	const pages = groups(entries).filter(({ label }) => !without.includes(label)).flatMap(({ pages }) => pages);
	const title = without.length ? `Levee documentation, without ${without.join(', ')}` : 'Levee documentation';
	return [header(title), ...pages.map(({ title, url, markdown }) => `# ${title}\n\nURL: ${url}\n\n${markdown}`)].join('\n\n') + '\n';
}
