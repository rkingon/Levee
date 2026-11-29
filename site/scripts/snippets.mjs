// Refreshes every page's copy of each snippet it names from docs/Examples: what `npm test` holds the pages to.
import fs from 'node:fs';
import path from 'node:path';
import { read, root } from '../src/lib/source.mjs';
import { expand, snippets } from '../src/lib/snippets.mjs';
import { markdownFiles } from './docs.mjs';

const all = snippets();
const changed = markdownFiles().filter((file) => {
	const text = read(file);
	const fresh = expand(text, file, all);
	if (fresh !== text) fs.writeFileSync(path.join(root, file), fresh);
	return fresh !== text;
});
console.log(changed.length ? `snippets: refreshed ${changed.join(', ')}.` : 'snippets: every copy is the source\'s.');
