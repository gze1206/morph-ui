import {createHash} from 'node:crypto';
import {percentiles} from './phase2-benchmark.mjs';
const [operation] = process.argv.slice(2);
const chunks = [];
for await (const chunk of process.stdin) chunks.push(chunk);
const bytes = Buffer.concat(chunks);
const input = bytes.toString('utf8');
if (operation === 'sha256') process.stdout.write(createHash('sha256').update(bytes).digest('hex') + '\n');
else if (operation === 'stringify') process.stdout.write(JSON.stringify(JSON.parse(input)));
else if (operation === 'fixture-hash') {
  const {paths, files} = JSON.parse(input);
  const map = Object.fromEntries(paths.map(path => [path, files[path]]));
  process.stdout.write((paths.length === 1 ? map[paths[0]] : createHash('sha256').update(JSON.stringify(map)).digest('hex')) + '\n');
}
else if (operation === 'percentiles') process.stdout.write(JSON.stringify(percentiles(JSON.parse(input))));
else { process.stderr.write('unknown operation\n'); process.exitCode = 1; }
