// The trials are an answer key: no run of their words is docs. Compared as words, not lines, so a phrase quoted inside a
// line, or wrapped across two, is still found.
export const words = (text) =>
	text
		.toLowerCase()
		.replace(/[`*_>#|[\](){}"“”‘’',.;:!?]/g, ' ')
		.split(/\s+/)
		.filter(Boolean);

/** Every run of `n` words of `trial` that's also in `text`, each once. */
export function leaks(trial, text, n = 8) {
	const have = new Set();
	const w = words(text);
	for (let i = 0; i + n <= w.length; i++) have.add(w.slice(i, i + n).join(' '));
	const t = words(trial);
	const found = [];
	for (let i = 0; i + n <= t.length; i++) {
		const run = t.slice(i, i + n).join(' ');
		if (have.has(run) && !found.includes(run)) found.push(run);
	}
	return found;
}

/** Levee's own words that a trial quotes, as its normalised words: the docs had them first. */
export const quoted = [
	// The roles a Tool may reference, from the roles' own table.
	'what a host sees but client and projection',
	// The brief's shape for a value with a fixed format.
	'valueobject typeof string pattern = in kernel its converter',
	// LEVEE023's wrong shape, in docs/rules.md.
	'a key made where it s sent a new one each run',
];
