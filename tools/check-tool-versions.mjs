export function checkVersions(mise, globalJson, ci) {
  const errors = [];
  const dotnet = /^dotnet\s*=\s*"([^"]+)"\s*$/m.exec(mise)?.[1];
  const node = /^node\s*=\s*"([^"]+)"\s*$/m.exec(mise)?.[1];
  let sdk;
  try { sdk = JSON.parse(globalJson).sdk.version; } catch { errors.push('invalid global.json'); }
  if (!dotnet || dotnet !== sdk) errors.push('mise and global.json dotnet versions differ');
  const nodes = [...ci.matchAll(/^\s*node-version:\s*['"]?([^'"\s]+)['"]?\s*$/gm)].map(m => m[1]);
  const actions = [...ci.matchAll(/uses:\s*actions\/setup-node@/g)].length;
  if (!node || !actions || nodes.length !== actions || nodes.some(v => v !== node)) errors.push('mise and CI Node versions differ');
  if (!/global-json-file:\s*global\.json/.test(ci)) errors.push('CI must use global.json');
  return errors;
}
