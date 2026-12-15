import {createHash} from 'node:crypto';
import {percentiles} from './phase2-benchmark.mjs';
const [operation] = process.argv.slice(2);
let input = '';
for await (const chunk of process.stdin) input += chunk;
if (operation === 'sha256') process.stdout.write(createHash('sha256').update(input, 'utf8').digest('hex') + '\n');
else if (operation === 'stringify') process.stdout.write(JSON.stringify(JSON.parse(input)));
else if (operation === 'percentiles') process.stdout.write(JSON.stringify(percentiles(JSON.parse(input))));
else { process.stderr.write('unknown operation\n'); process.exitCode = 1; }
