import tailwindcss from '@tailwindcss/vite';
import { defineConfig } from 'vite';
import levee from './.levee/vite.js';

export default defineConfig({ plugins: [levee(), tailwindcss()] });
