// Phase 6 (§9 risk, D71). The dependency rule that makes the shared library render in BOTH surfaces:
// @auditorcopilot/shared must import NO Office.js, Electron, or Node builtins. CI fails on a forbidden
// import so the Office.js binding and the Electron shell stay in their own surfaces.
import { readFileSync, readdirSync, statSync } from 'node:fs';
import path from 'node:path';

const SHARED_ROOT = path.resolve(__dirname, '../../src/shared');

function walk(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const p = path.join(dir, name);
    if (name === 'node_modules') return [];
    return statSync(p).isDirectory() ? walk(p) : [p];
  }).filter((p) => /\.(ts|tsx)$/.test(p));
}

const FORBIDDEN = [
  /from\s+['"]electron['"]/,
  /require\(\s*['"]electron['"]\s*\)/,
  /from\s+['"]node:[^'"]+['"]/,
  /from\s+['"](fs|path|child_process|os|http|https)['"]/,
  /\bOffice\./,
  /\bExcel\.run\b/,
  /from\s+['"]office-js['"]/,
];

describe('@auditorcopilot/shared import purity (D71)', () => {
  const files = walk(SHARED_ROOT);

  it('finds shared source files to scan', () => {
    expect(files.length).toBeGreaterThan(5);
  });

  // Strip // line and /* block */ comments so the rule scans CODE, not the docs that mention Office.js.
  const stripComments = (src: string) =>
    src.replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:])\/\/.*$/gm, '$1');

  it.each(files.map((f) => [path.relative(SHARED_ROOT, f), f] as const))(
    '%s imports no Office.js / Electron / Node builtin',
    (_rel, file) => {
      const src = stripComments(readFileSync(file, 'utf8'));
      for (const pattern of FORBIDDEN) {
        expect(pattern.test(src)).toBe(false);
      }
    },
  );
});
