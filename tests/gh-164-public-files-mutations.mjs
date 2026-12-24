import {cpSync, mkdtempSync, readFileSync, writeFileSync, rmSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {tmpdir} from 'node:os';
import {join, resolve} from 'node:path';

const root=resolve('.'), scratch=mkdtempSync(join(tmpdir(),'morph-public-mutations-'));
const mutations=[
  ['finding-output', 'if count > 0 then\n            failed <- true', 'if false then\n            failed <- true'],
  ['finding-exit', 'if failed then 1\n    else', 'if false then 1\n    else'],
  ['file-size', 'readBounded full rawLimit', 'readBounded full (rawLimit + 1)'],
  ['relative-output', '{relative}: {count} private path finding(s)', '{full}: {count} private path finding(s)'],
  ['outside-root', 'if Path.IsPathRooted relative || relative = ".." || relative.StartsWith(".." + string Path.DirectorySeparatorChar, StringComparison.Ordinal) then', 'if false then'],
  ['private-name', 'if publicFindingCount pathInput.RootElement > 0 then invalidArg', 'if false then invalidArg'],
  ['control-path', "if relative |> Seq.exists (fun c -> Char.IsControl c || c = '\\u2028' || c = '\\u2029') then", 'if false then'],
  ['unicode-guard', "if value.Contains('\\u0130') then invalidArg", "if false then invalidArg"]
];
try {
  const project=join(scratch,'MeasurementHost'); cpSync('tools/MeasurementHost',project,{recursive:true,filter:p=>!/[\\/](bin|obj)([\\/]|$)/.test(p)});
  const source=join(project,'Program.fs'), original=readFileSync(source,'utf8').replace(/\r\n/g,'\n');
  for(const [name,before,after] of mutations) {
    if(!original.includes(before)) throw new Error(`missing mutation ${name}`);
    writeFileSync(source,original.replace(before,after));
    const build=spawnSync('dotnet',['build',project,'--disable-build-servers','--nologo'],{encoding:'utf8',timeout:120000});
    if(build.status!==0) throw new Error(`${name} build failed: ${build.stdout} ${build.stderr}`);
    const dll=join(project,'bin/Debug/net11.0/MeasurementHost.dll');
    const run=spawnSync(process.execPath,['--test',join(root,'tests/gh-164-public-files.test.mjs')],{cwd:root,env:{...process.env,MORPH_PUBLIC_DLL:dll},encoding:'utf8',timeout:60000});
    if(run.status===0 || !run.stdout.includes('not ok')) throw new Error(`${name} survived: ${run.stdout} ${run.stderr}`);
    console.log(`Mutation rejected: ${name}`);
  }
} finally { rmSync(scratch,{recursive:true,force:true}); }
