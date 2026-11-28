import fs from 'node:fs';
import path from 'node:path';
import { base, mapProse, read, repo, root, rules } from './source.mjs';

const out = path.join(root, 'site/src/content/docs');

const pages = [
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

// docs/README.md's one line per page is the curated summary; elsewhere the first sentence stands in.
const summaries = new Map(
	[...read('docs/README.md').matchAll(/^- \[[^\]]+\]\(([^)]+)\): (.+)$/gm)].map(([, file, line]) => [`docs/${file}`, line]),
);

function summary(source, body) {
	const paragraph = body.trim().split(/\n\s*\n/)[0].replace(/\s*\n\s*/g, ' ');
	const line = summaries.get(source) ?? /^.+?\.(?=\s|$)/.exec(paragraph)?.[0] ?? paragraph;
	return line[0].toUpperCase() + line.slice(1);
}

const slugOf = new Map([...pages.map((p) => [p.source, p.slug + '/']), ['docs/rules.md', 'rules/']]);

const sources = [...pages.map((p) => p.source), 'docs/rules.md', 'src/Levee.Analyzers/Descriptors.cs'];

// Repository links should keep readers on the rendered page when one exists.
function relink(markdown, source) {
	return mapProse(markdown, (line) =>
		line.replace(/\]\(([^)\s]+)\)/g, (whole, target) => {
			if (/^(https?:|mailto:|#)/.test(target)) return whole;
			const [file, hash = ''] = target.split(/(?=#)/);
			const resolved = path.posix.normalize(path.posix.join(path.posix.dirname(source), file));
			const slug = slugOf.get(resolved);
			return `](${slug ? base + slug : `${repo}/blob/main/${resolved}`}${hash})`;
		}),
	);
}

function frontmatter(fields) {
	return '---\n' + Object.entries(fields).map(([k, v]) => `${k}: ${JSON.stringify(v)}`).join('\n') + '\n---\n\n';
}

function write(slug, fields, body) {
	const file = path.join(out, slug + '.md');
	fs.mkdirSync(path.dirname(file), { recursive: true });
	fs.writeFileSync(file, frontmatter(fields) + body.trim() + '\n');
}

const edit = (source) => `${repo}/edit/main/${source}`;

function sync() {
	fs.rmSync(out, { recursive: true, force: true });

	for (const { source, slug, title, description } of pages) {
		const markdown = read(source);
		const h1 = /^# (.+)$/m.exec(markdown);
		if (!h1) throw new Error(`${source} has no "# Title".`);
		const body = markdown.replace(h1[0], '');
		write(
			slug,
			{ title: title ?? h1[1], description: description ?? summary(source, body), editUrl: edit(source) },
			relink(body, source),
		);
	}

	const { intro, list } = rules();
	const table = ['| Rule | Title |', '|---|---|', ...list.map((r) => `| [${r.id}](${base}rules/${r.slug}/) | ${r.title} |`)];
	write(
		'rules/index',
		{
			title: 'Rules',
			description: summary('docs/rules.md', intro),
			editUrl: edit('docs/rules.md'),
			sidebar: { label: 'All rules', order: 0 },
		},
		relink(intro, 'docs/rules.md') + '\n\n' + table.join('\n'),
	);

	list.forEach((rule, i) => {
		write(
			`rules/${rule.slug}`,
			{ title: `${rule.id}: ${rule.title}`, editUrl: edit('docs/rules.md'), sidebar: { label: rule.id, order: i + 1 } },
			relink(rule.body, 'docs/rules.md'),
		);
	});
}

export function leveeDocs() {
	return {
		name: 'levee-docs',
		hooks: {
			'astro:config:setup': ({ addWatchFile, logger }) => {
				sync();
				for (const source of sources) addWatchFile(path.join(root, source));
				logger.info(`Generated src/content/docs from the repository Markdown.`);
			},
		},
	};
}
