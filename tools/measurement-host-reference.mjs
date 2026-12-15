import {createHash} from 'node:crypto';
import {percentiles} from './phase2-benchmark.mjs';
const [operation] = process.argv.slice(2);
const chunks = [];
for await (const chunk of process.stdin) chunks.push(chunk);
const bytes = Buffer.concat(chunks);
const input = bytes.toString('utf8');
try {
if (operation === 'sha256') process.stdout.write(createHash('sha256').update(bytes).digest('hex') + '\n');
else if (operation === 'stringify') process.stdout.write(JSON.stringify(JSON.parse(input)));
else if (operation === 'fixture-hash') {
  const {paths, files} = JSON.parse(input);
  if (!Array.isArray(paths) || !files || typeof files !== 'object' || Array.isArray(files) ||
      paths.some(path => typeof path !== 'string' || !Object.hasOwn(files, path) || typeof files[path] !== 'string' || !/^[0-9a-f]{64}$/.test(files[path]))) throw new TypeError('invalid input');
  const map = Object.fromEntries(paths.map(path => [path, files[path]]));
  process.stdout.write((paths.length === 1 ? map[paths[0]] : createHash('sha256').update(JSON.stringify(map)).digest('hex')) + '\n');
}
else if (operation === 'percentiles') {
  const values = JSON.parse(input);
  if (!Array.isArray(values) || values.some(value => typeof value !== 'number')) throw new TypeError('invalid input');
  process.stdout.write(JSON.stringify(percentiles(values)));
}
else { process.stderr.write('invalid-operation\n'); process.exitCode = 1; }
} catch (error) {
  process.stderr.write((error instanceof SyntaxError ? 'invalid-json' : 'invalid-input') + '\n');
  process.exitCode = 1;
}
