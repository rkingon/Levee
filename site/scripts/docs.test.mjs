import assert from 'node:assert/strict';
import { test } from 'node:test';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { decisions, front, manifest, pages, parseDecision, read, repo, root } from '../src/lib/source.mjs';
import { leaks, quoted } from './leaks.mjs';
import { expand, regions, snippets, uncompiled, unbuilt } from '../src/lib/snippets.mjs';
import { ref, tool, versioned } from '../src/lib/llms.mjs';
import { decision, decisionAnchors, decisionPageTexts, linkTargets, relinker } from '../src/lib/sync.mjs';
import { lands, published, reaches, releasedTags } from './moved.mjs';
import { brokenLinks, decisionProblems, guideProblems, linkedFiles, siteAnchors, staleSnippets, startPages } from './docs.mjs';

test("every page's copy of a snippet is the source's (npm run snippets)", () => {
	assert.deepEqual(staleSnippets(), []);
});

test('a page naming a snippet no example has fails', () => {
	assert.throws(() => expand('<!-- snippet: no-such-snippet -->\n', 'docs/x.md', snippets()), /names the snippet no-such-snippet/);
});

test('a copy is refreshed whole, and stripped for the site', () => {
	const all = new Map([['shape', { file: 'docs/Examples/X.cs', code: 'var x = 1;' }]]);
	const stale = '<!-- snippet: shape -->\n```csharp\nold\n```\n<!-- end-snippet -->\nafter';
	assert.equal(expand(stale, 'docs/x.md', all), '<!-- snippet: shape -->\n```csharp\nvar x = 1;\n```\n<!-- end-snippet -->\nafter');
	assert.equal(expand(stale, 'docs/x.md', all, { strip: true }), '```csharp\nvar x = 1;\n```\nafter');
	assert.equal(expand('<!-- snippet: shape -->\n', 'docs/x.md', all), '<!-- snippet: shape -->\n```csharp\nvar x = 1;\n```\n<!-- end-snippet -->\n');
});

test('a snippet holds another whole, without its markers', () => {
	const file = 'docs/Examples/Examples.Tool/X.cs';
	const projects = new Set(['docs/Examples/Examples.Tool/Examples.Tool.csproj']);
	const source = '// begin-snippet: whole\nvar a = 1;\n    // begin-snippet: step\n    var b = 2;\n    // end-snippet\nvar c = 3;\n// end-snippet\n';
	const found = regions(file, source, new Map(), projects);
	assert.equal(found.get('whole').code, 'var a = 1;\n    var b = 2;\nvar c = 3;');
	assert.equal(found.get('step').code, 'var b = 2;');
	assert.throws(() => regions(file, '// begin-snippet: a\n// begin-snippet: a\n// end-snippet\n// end-snippet\n', new Map(), projects), /snippet a is also in/);
	assert.throws(() => regions(file, '// begin-snippet: a\n// begin-snippet: b\n// end-snippet\n', new Map(), projects), /snippet a never ends/);
});

test("a web's Razor and TypeScript are snippets too, each fenced in its language", () => {
	const all = snippets();
	assert.equal(all.get('web-layout')?.language, 'razor');
	assert.equal(all.get('web-element')?.language, 'ts');
	assert.ok([...all.values()].every((s) => !/\/(node_modules|\.levee|wwwroot)\//.test(s.file)), 'A snippet was read from what a build writes.');
});

test('every guide follows the template, or is marked a stub or pending its rewrite', () => {
	const list = decisions();
	assert.deepEqual(pages().filter((p) => p.guide).flatMap((p) => guideProblems(p.source, read(p.source), list)), []);
});

test("the template refuses a guide out of order, a long opinion, no snippet, and no decision it didn't take", () => {
	const list = [{ file: 'x.md', status: 'held' }];
	const page = (decides, write, notHere) =>
		`# G\n\n## Levee decides\n\n${decides}\n\n## You write\n\n${write}\n\n## More\n\nx\n\n## What holds it\n\nx\n\n## Your choice\n\nx\n\n## Not here\n\n${notHere}\n`;
	assert.deepEqual(guideProblems('g.md', page('One. Two.', '<!-- snippet: s -->', '- [x](decisions/x.md)'), list), []);
	assert.deepEqual(guideProblems('g.md', page('One. Two.', '<!-- snippet: s -->', 'None yet.'), list), []);
	assert.equal(guideProblems('g.md', page('One. Two. Three. Four.', '<!-- snippet: s -->', 'None yet.'), list).length, 1);
	assert.equal(guideProblems('g.md', page('One. Two.', '```sh\nx\n```', 'None yet.'), list).length, 1);
	assert.equal(guideProblems('g.md', page('One. Two.', '<!-- snippet: s -->', '- [x](decisions/y.md)'), list).length, 1);
	assert.equal(guideProblems('g.md', '# G\n\n## You write\n\n## Levee decides\n\n## What holds it\n\n## Your choice\n\n## Not here\n', list).length, 1);
	// A stub has the template's sections, written or not; a pending page that has them should say so.
	assert.deepEqual(guideProblems('g.md', '# G\n\n<!-- guide: stub -->\n\n## Levee decides\n\n## You write\n\n## What holds it\n\n## Your choice\n\n## Not here\n', list), []);
	assert.equal(guideProblems('g.md', '# G\n\n<!-- guide: pending -->\n\n## Levee decides\n\n## You write\n\n## What holds it\n\n## Your choice\n\n## Not here\n', list).length, 1);
});

test('every link reaches a file, a page the site serves, and a heading it has', () => {
	const anchors = siteAnchors();
	assert.deepEqual(linkedFiles().flatMap((file) => brokenLinks(file, read(file), anchors)), []);
});

test('a link to no file, no heading or no page fails', () => {
	const anchors = siteAnchors();
	const broken = brokenLinks(
		'docs/x.md',
		'[a](jobs.md#no-such-heading) [b](nowhere.md) [c](https://rkingon.github.io/Levee/nowhere/) [d](https://rkingon.github.io/Levee/decisions/#no-such) [e](jobs.md#scheduled-work) [f](https://rkingon.github.io/Levee/rules/levee004/)',
		anchors,
	);
	assert.equal(broken.length, 4, broken.join('\n'));
});

test('every decision says its status, release, where it came from and why', () => {
	assert.deepEqual(decisionProblems(), []);
});

test("a decision's release is a version, or next until a release stamps it", () => {
	const decision = (release) => ({ file: 'x.md', slug: 'x', title: 'X', body: '**Why:** A reason.', status: 'built', release, from: 'a trial' });
	assert.deepEqual(decisionProblems([decision('0.7.0'), decision('next')]), []);
	assert.deepEqual(decisionProblems([decision('soon')]), [`docs/decisions/x.md: release "soon" isn't a version, or next.`]);
});

test('every guarantee the front page shows links what holds it and a test that proves it', () => {
	const holds = /^## What it holds\n([\s\S]*?)(?=^## )/m.exec(front())?.[1];
	assert.ok(holds, "README.md's front block has no \"## What it holds\".");
	const guarantees = holds.split(/^- /m).slice(1);
	assert.ok(guarantees.length > 0);
	for (const g of guarantees) {
		const title = /^\*\*(.+?)\*\*/.exec(g)?.[1] ?? g.slice(0, 40);
		assert.match(g, /\]\(docs\/[a-z/-]+\.md#/, `${title} links no rule, check or guide section.`);
		assert.match(g, /\]\(https:\/\/github\.com\/rkingon\/Levee\/blob\/main\/tests\/[^)]+\.cs\)/, `${title} links no test that proves it.`);
		for (const [, file] of g.matchAll(/\]\(https:\/\/github\.com\/rkingon\/Levee\/blob\/main\/([^)#]+)/g)) {
			assert.ok(fs.existsSync(path.join(root, file)), `${title} links ${file}, which doesn't exist.`);
		}
	}
});

test("the start pages and the README show only compiled C#", () => {
	assert.deepEqual(startPages().flatMap((file) => uncompiled(read(file)).map((line) => `${file}:${line}`)), []);
});

test('C# not pulled from a snippet is found, and a written guide with it fails', () => {
	assert.deepEqual(uncompiled('<!-- snippet: a -->\n```csharp\nx\n```\n\n```csharp\ny\n```\n```sh\nz\n```'), [6]);
	const page = '# G\n\n## Levee decides\n\nOne. Two.\n\n## You write\n\n<!-- snippet: s -->\n```csharp\nx\n```\n\n```csharp\nnot compiled\n```\n\n## What holds it\n\nx\n\n## Your choice\n\nx\n\n## Not here\n\nNone yet.\n';
	assert.equal(guideProblems('g.md', page, []).length, 1);
});

test('a snippet outside every project the solution builds is refused', () => {
	const projects = new Set(['docs/Examples/Examples.Domain/Examples.Domain.csproj']);
	const exists = (p) => ['docs/Examples/Examples.Domain/Examples.Domain.csproj', 'docs/Examples/Examples.Stray/Examples.Stray.csproj'].includes(p);
	assert.equal(unbuilt('docs/Examples/Examples.Domain/Note.cs', projects, exists), undefined);
	assert.equal(unbuilt('docs/Examples/Wrong/Levee004.cs', projects, exists), undefined);
	assert.match(unbuilt('docs/Examples/Loose.cs', projects, exists), /in no project/);
	assert.match(unbuilt('docs/Examples/Examples.Stray/X.cs', projects, exists), /doesn't build/);
});

test("a page's link to main's files on GitHub names the tree its build is of, as its relative links do", () => {
	const relinked = relinker(new Map())(read('docs/quickstart.md'), 'docs/quickstart.md');
	assert.ok(relinked.includes(`(${repo}/blob/${ref}/CHANGELOG.md)`), 'the changelog link names the build\'s tree');
	assert.doesNotMatch(relinked, /github\.com\/rkingon\/Levee\/(blob|tree)\/main\//);
	assert.equal(relinker(new Map())('[c](https://github.com/rkingon/Levee/tree/main/docs/changelog)', 'docs/roadmap.md'), `[c](${repo}/tree/${ref}/docs/changelog)`);
});

test("two decisions of one title are each linked at the anchor the decisions page gives it, as the tool opens it", () => {
	const list = decisions();
	const held = 'a-vendors-held-connection';
	const built = list.find((d) => d.slug === 'a-vendors-socket-held-for-a-term');
	assert.equal(built.supersedes, held);
	const at = '/Levee/decisions/#a-vendors-connection-held-open-by-one-node-at-a-time';
	const relink = relinker(linkTargets(pages(), list));
	assert.equal(relink(`[it](${held}.md)`, `docs/decisions/${built.file}`), `[it](${at}-1)`);
	assert.equal(relink(`[it](${built.file})`, `docs/decisions/${held}.md`), `[it](${at})`);
	assert.match(decision(built, list), /supersedes \[A vendor's connection held open, by one node at a time\]\(#a-vendors-connection-held-open-by-one-node-at-a-time-1\)/);
	assert.ok(siteAnchors().get('decisions').has('a-vendors-connection-held-open-by-one-node-at-a-time-1'));
});

test('a superseded decision says what superseded it, whole or in part, on the decisions page and as why-not answers it', () => {
	const list = decisions();
	const relink = relinker(linkTargets(pages(), list));
	const { ids } = decisionAnchors(list);
	const { index, whyNot } = decisionPageTexts(list, relink);
	const section = (page, title) => {
		const at = page.indexOf(`### ${title}\n`);
		assert.ok(at >= 0, title);
		const end = page.slice(at + 1).search(/\n##+ /);
		return end < 0 ? page.slice(at) : page.slice(at, at + 1 + end);
	};
	for (const [old, later, partly] of [
		['a-vendors-held-connection', 'a-vendors-socket-held-for-a-term', false],
		['oauth-refresh-is-two-sends', 'provider-client-credentials', true],
	]) {
		const [d, successor] = [old, later].map((slug) => list.find((x) => x.slug === slug));
		assert.equal(successor.supersedes, old);
		const meta = `${partly ? 'partly ' : ''}superseded by [${successor.title}](#${ids.get(later)})`;
		assert.ok(decision(d, list).split('\n')[2].endsWith(` · ${meta}`), old);
		assert.ok(index.includes(relink(decision(d, list), `docs/decisions/${d.file}`)), old);
		const answer = section(whyNot, d.title);
		assert.ok(answer.startsWith(`### ${d.title}\n\n${partly ? 'Partly superseded' : 'Superseded'} by [`), old);
		assert.ok(answer.includes(`](/Levee/decisions/#${ids.get(later)})`), old);
		assert.ok(answer.includes(`[Why →](/Levee/decisions/#${ids.get(old)})`), old);
	}
	assert.equal(ids.get('a-vendors-held-connection'), `${ids.get('a-vendors-socket-held-for-a-term')}-1`);
});

test("a rule's link to another rule's section is to that rule's page, as every page's is", () => {
	const relink = relinker(new Map());
	const own = relink('[LEVEE120](#levee120-settings-are-a-record-the-apps-composition-binds)', 'docs/rules.md');
	assert.match(own, /\]\([^)]*rules\/levee120\/\)$/);
	assert.equal(relink('[below](#the-wrong-shape)', 'docs/rules.md'), '[below](#the-wrong-shape)');
	assert.equal(relink('[LEVEE120](#levee120-x)', 'docs/web.md'), '[LEVEE120](#levee120-x)');
});

test("a page's pinned tool is pinned to a release: the docs' own, or the latest before them", () => {
	const page = read('docs/quickstart.md');
	assert.match(page, /dotnet tool exec levee\.cli@<version> new Acme\.Billing/);
	assert.match(versioned(page, tool('0.0.1-alpha.5')), /dotnet tool exec levee\.cli@0\.0\.1-alpha\.5 new Acme\.Billing/);
	assert.doesNotMatch(versioned(page), /--prerelease levee\.cli new/);
	assert.match(versioned(page, tool('unreleased')), /dotnet tool exec levee\.cli@<version> new Acme\.Billing/);
});

test('every fragment a release published lands on a page and heading, or where it moved', () => {
	const tags = releasedTags();
	assert.ok(tags.length > 0, 'No release tag has a site: fetch the tags (git fetch --tags).');
	const site = siteAnchors();
	assert.deepEqual([...published(tags).keys()].filter((key) => !lands(key, site)), []);
});

// A tag's files in memory, read as moved.mjs's tagged() reads a tag's.
const tree = (files) => ({
	read: (f) => files[f],
	exists: (f) => f in files,
	list: (dir) => [...new Set(Object.keys(files).filter((f) => f.startsWith(`${dir}/`)).map((f) => f.slice(dir.length + 1).split('/')[0]))],
	manifest: () => JSON.parse(files['docs/sidebar.json']),
});
const docs = {
	'README.md': '# Levee\n\n## Install\n',
	'docs/why.md': '# Why\n\n## Where you decide\n',
	'docs/contributing.md': '# Contributing\n\n## A decision\n',
	'docs/rules.md': '# Rules\n\nWhat holds.\n\n## LEVEE001: A rule\n\n### Why\n',
	'docs/reference/rule-messages.md': '## LEVEE001\n\nFix: this.\n',
	'docs/decisions/a.md': '---\nstatus: built\n---\n\n# A question\n\nAn answer.\n',
};

test("a sidebar tag published what its own manifest lists, and a tag before it every markdown file", () => {
	const sidebar = {
		sections: [{ label: 'Start', pages: ['why', 'rules', 'decisions'] }],
		generated: { rules: '', decisions: '', 'decisions/why-not': '' },
		moved: { overview: { to: 'why', fragments: { packages: 'why/' } } },
	};
	const trees = { sidebar: tree({ ...docs, 'docs/sidebar.json': JSON.stringify(sidebar) }), before: tree(docs) };
	const keys = (tag) => [...published([tag], (t) => trees[t]).keys()].sort();
	assert.deepEqual(keys('sidebar'), [
		'decisions#', 'decisions#a-question', 'decisions#built', 'decisions/why-not#', 'overview#', 'overview#packages',
		'rules#', 'rules/levee001#', 'rules/levee001#why', 'why#', 'why#where-you-decide',
	]);
	assert.deepEqual(keys('before'), ['contributing#', 'contributing#a-decision', 'overview#', 'overview#install', 'why#', 'why#where-you-decide']);
});

test("a moved page isn't published, a page that stayed is, and every moved fragment's target is somewhere", () => {
	const site = siteAnchors();
	for (const [slug, m] of Object.entries(manifest().moved)) {
		assert.equal(site.has(slug), m.to === undefined, `${slug} is ${site.has(slug) ? '' : 'not '}a page, but ${m.to === undefined ? 'stayed' : 'moved'}.`);
		if (m.to) assert.ok(site.has(m.to), `${slug} moved to ${m.to}, which isn't a page.`);
		for (const [id, target] of Object.entries(m.fragments ?? {})) assert.ok(reaches(target, site), `${slug}#${id} moved to ${target}, which isn't there.`);
	}
});

test("a fragment the page that took it doesn't have, and nothing maps, doesn't land", () => {
	const site = siteAnchors();
	const moved = { overview: { to: 'why' }, decisions: { fragments: {} } };
	assert.equal(lands('overview#an-operation', site, moved), false);
	assert.equal(lands('decisions#trust-model', site, moved), false);
	assert.equal(lands('overview#', site, moved), true);
	assert.equal(lands('catalog#whats-in-it', site, { catalog: { to: 'clients' } }), true);
	assert.equal(lands('nowhere#', site, moved), false);
});

test("a trial's words are found quoted inside a line or wrapped across two, and Levee's own quoted back aren't", () => {
	const trial = 'The spec says "every change records who made it and when, for the audit" and moves on.';
	assert.equal(leaks(trial, 'Every app has\n"every change records who made it and when, for the audit", and Levee recorded it.').length > 0, true);
	assert.deepEqual(leaks(trial, 'Who changed a record, and when, is something every app is asked for.'), []);
	assert.ok(quoted.every((run) => run.split(' ').length >= 8));
});

test('a checkout with CRLF line ends reads as LF', () => {
	const file = path.join(os.tmpdir(), `levee-crlf-${process.pid}.md`);
	fs.writeFileSync(file, '---\r\nstatus: built\r\nrelease: 0.0.1-alpha.5\r\nfrom: a trial\r\n---\r\n\r\n# A question\r\n\r\nAn answer.\r\n\r\n**Why:** A reason.\r\n');
	try {
		const text = read(path.relative(root, file));
		assert.doesNotMatch(text, /\r/);
		assert.equal(parseDecision('x.md', text).status, 'built');
		assert.equal(parseDecision('x.md', fs.readFileSync(file, 'utf8')).title, 'A question');
	} finally {
		fs.rmSync(file);
	}
});
