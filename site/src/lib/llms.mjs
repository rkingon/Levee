import { execFileSync } from 'node:child_process';
import { base, description, mapProse, origin, root } from './source.mjs';
import { sidebar } from './sidebar.mjs';

// CI checks out with full history, so the latest release tag is reachable; a shallow or tagless clone has none.
export const version = (() => {
	try {
		const tag = execFileSync('git', ['describe', '--tags', '--abbrev=0', '--match', 'v*'], {
			cwd: root,
			encoding: 'utf8',
			stdio: ['ignore', 'pipe', 'ignore'],
		});
		return tag.trim().replace(/^v/, '');
	} catch {
		return 'unreleased';
	}
})();

const byOrder = (a, b) =>
	(a.data.sidebar?.order ?? Infinity) - (b.data.sidebar?.order ?? Infinity) || a.id.localeCompare(b.id);

// A reader of one file has no page to resolve a relative link against.
const absolute = (markdown, url) =>
	mapProse(markdown, (line) => line.replaceAll(`](${base}`, `](${origin}`).replaceAll('](#', `](${url}#`));

export function groups(entries) {
	const byId = new Map(entries.map((entry) => [entry.id, entry]));
	const page = (entry) => {
		const url = `${origin}${entry.id}/`;
		return { title: entry.data.title, description: entry.data.description, url, markdown: absolute(entry.body.trim(), url) };
	};
	return sidebar.map(({ label, items }) => ({
		label,
		pages: items
			.flatMap((item) => {
				if (typeof item === 'string') {
					const entry = byId.get(item);
					if (!entry) throw new Error(`The sidebar names "${item}", which has no page.`);
					return [entry];
				}
				const dir = item.autogenerate.directory;
				return entries.filter((e) => e.id === dir || e.id.startsWith(dir + '/')).sort(byOrder);
			})
			.map(page),
	}));
}

const header = (title) =>
	[
		`# ${title}`,
		`> ${description}`,
		`Version: ${version}. These docs build from \`main\`, which can be ahead of the latest release.`,
	].join('\n\n');

export function index(entries) {
	const segments = [
		header('Levee'),
		`Every page below as one markdown file: [llms-full.txt](${origin}llms-full.txt). Without the reference pages: [llms-small.txt](${origin}llms-small.txt).`,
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
