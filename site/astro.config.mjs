// @ts-check
import { defineConfig, fontProviders } from 'astro/config';
import { unified } from '@astrojs/markdown-remark';
import starlight from '@astrojs/starlight';
import mermaid from 'astro-mermaid';
import { base, description, repo, rules, site } from './src/lib/source.mjs';
import { sidebar } from './src/lib/sidebar.mjs';
import { leveeDocs } from './src/lib/sync.mjs';
import remarkRuleLinks from './src/plugins/remark-rule-links.mjs';

export default defineConfig({
	site,
	base,
	// Diagnostic help links need a stable canonical URL.
	trailingSlash: 'always',
	fonts: [
		{
			name: 'DM Sans',
			cssVariable: '--sl-font',
			provider: fontProviders.local(),
			display: 'optional',
			options: { variants: [{
				src: ['@fontsource-variable/dm-sans/files/dm-sans-latin-wght-normal.woff2'],
				weight: '100 1000',
				style: 'normal',
			}] },
		},
		{
			name: 'Barlow Condensed',
			cssVariable: '--display',
			provider: fontProviders.local(),
			display: 'optional',
			options: { variants: [{
				src: ['@fontsource/barlow-condensed/files/barlow-condensed-latin-600-normal.woff2'],
				weight: 600,
				style: 'normal',
			}] },
		},
	],
	markdown: {
		processor: unified({ remarkPlugins: [[remarkRuleLinks, { ids: rules().list.map((r) => r.id), base }]] }),
	},
	integrations: [
		leveeDocs(),
		// Before Starlight, so a ```mermaid block is a diagram rather than code; llms-full.txt keeps it as text.
		mermaid({ autoTheme: true }),
		starlight({
			title: 'Levee',
			description,
			social: [{ icon: 'github', label: 'GitHub', href: repo }],
			components: {
				Head: './src/components/Head.astro',
				Hero: './src/components/HomeHero.astro',
			},
			customCss: ['./src/styles/custom.css'],
			sidebar,
		}),
	],
});
