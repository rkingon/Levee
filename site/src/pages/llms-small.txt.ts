import type { APIRoute } from 'astro';
import { getCollection } from 'astro:content';
import { full, smallWithout } from '../lib/llms.mjs';

export const GET: APIRoute = async () => new Response(full(await getCollection('docs'), { without: smallWithout }));
