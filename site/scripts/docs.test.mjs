import assert from 'node:assert/strict';
import { test } from 'node:test';
import { decisions, pages, read } from '../src/lib/source.mjs';
import { expand, snippets } from '../src/lib/snippets.mjs';
import { brokenLinks, decisionProblems, guideProblems, linkedFiles, siteAnchors, staleSnippets } from './docs.mjs';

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
	assert.equal(guideProblems('g.md', page('One. Two.', '```csharp\nx\n```', 'None yet.'), list).length, 1);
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
