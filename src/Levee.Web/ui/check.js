// A web's scripts held to Levee's rules by its dotnet build, not only by Vite (Levee.Web.targets' LeveeWebCheckScripts).
// Run from the web's ui/.levee, where checks.js finds Vite's parser among the web's own packages:
//   node .levee/check.js <ui>   prints each problem as MSBuild reads an error and exits 1; exits 3 when the rules can't run
import { realpathSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

/** Exits 3 for "the rules didn't run", which the build says as a warning with this line, rather than as a failure. */
const unchecked = (why) => {
  console.log(why);
  process.exit(3);
};

if (process.argv[1] !== undefined && realpathSync(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const ui = process.argv[2];
  if (ui === undefined) {
    console.error('Usage: node check.js <ui>');
    process.exit(2);
  }
  let checks;
  try {
    checks = await import('./checks.js');
  } catch (error) {
    if (error?.code !== 'ERR_MODULE_NOT_FOUND') throw error;
    unchecked(`its packages aren't installed, so there's no Vite to parse them with (${error.message.split('\n')[0]})`);
  }
  const problems = checks.checkWeb(ui);
  for (const problem of problems) console.log(checks.format(problem));
  process.exit(problems.length === 0 ? 0 : 1);
}
