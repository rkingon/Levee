import type { Plugin } from 'vite';

export interface LeveeOptions {
  /**
   * The most script one page may load, in KB gzipped: its entry and the elements its tags load, through its layouts,
   * the components it renders and the fragments it loads or its stream pushes. 40 unless set.
   */
  readonly scriptBudget?: number;
}

/**
 * Levee's Vite plugin: the web's entries (src/main.ts, src/main.css) and where they're built (wwwroot/dist) and served,
 * 'levee' aliased to the runtime, and Levee's rules over the web's scripts.
 */
export default function levee(options?: LeveeOptions): Plugin[];
