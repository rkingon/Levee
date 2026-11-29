// llms.txt and llms-full.txt follow the sidebar, so both read it from here.
export const sidebar = [
	{ label: 'Start', items: ['docs', 'overview', 'principles'] },
	{ label: 'Guides', items: ['aggregates', 'postgres', 'jobs', 'subscriptions', 'mcp', 'catalog', 'telemetry', 'providers'] },
	{ label: 'Rules', collapsed: true, items: [{ autogenerate: { directory: 'rules' } }] },
	{ label: 'Reference', items: ['decisions', 'benchmarks'] },
];
