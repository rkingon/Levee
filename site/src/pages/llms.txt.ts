import type { APIRoute } from 'astro';
import { getCollection } from 'astro:content';
import { index } from '../lib/llms.mjs';

export const GET: APIRoute = async () => new Response(index(await getCollection('docs')));
