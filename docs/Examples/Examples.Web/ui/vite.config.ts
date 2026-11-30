// begin-snippet: web-vite
import tailwindcss from '@tailwindcss/vite';
import { defineConfig } from 'vite';
import levee from './.levee/vite.js';

// Levee's plugin, copied into ui/.levee by the build: the entries, the runtime as 'levee', and the scripts' rules.
export default defineConfig({ plugins: [levee({ scriptBudget: 80 }), tailwindcss()] });
// end-snippet
