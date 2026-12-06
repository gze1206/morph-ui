export function checkVersions(mise, globalJson, ci) {
  const errors = [];
  const dotnet = /^dotnet\s*=\s*"([^"]+)"\s*$/m.exec(mise)?.[1];
  const node = /^node\s*=\s*"([^"]+)"\s*$/m.exec(mise)?.[1];
  let sdk;
  try { sdk = JSON.parse(globalJson).sdk.version; } catch { errors.push('invalid global.json'); }
  if (!dotnet || dotnet !== sdk) errors.push('mise and global.json dotnet versions differ');

  // Accept only the explicit, indented setup-action form used by this workflow.
  // Unexpected YAML structure fails closed rather than being treated as verified.
  const lines = ci.split(/\r?\n/);
  const found = { dotnet: 0, node: 0 };
  for (let i = 0; i < lines.length; i++) {
    const match = /^( *)(- )?uses:\s*actions\/setup-(dotnet|node)@\S+\s*(?:#.*)?$/.exec(lines[i]);
    if (!match) {
      if (/^\s*(?:- )?uses:\s*['\"]?actions\/setup-(?:dotnet|node)@/.test(lines[i])) errors.push('CI setup action uses an unsupported form');
      continue;
    }
    const kind = match[3];
    const indent = match[1].length - (match[2] ? 0 : 2);
    if (!match[2]) {
      let step = i - 1;
      while (step >= 0 && (!lines[step].trim() || /^\s*#/.test(lines[step]))) step--;
      if (indent < 0 || step < 0 || !lines[step].startsWith(' '.repeat(indent) + '- name: ')) {
        errors.push(`CI setup-${kind} uses an unsupported step form`);
        continue;
      }
    }
    found[kind]++;
    const section = [];
    for (let j = i + 1; j < lines.length; j++) {
      const line = lines[j];
      if (!line.trim() || /^\s*#/.test(line)) continue;
      const padding = /^ */.exec(line)[0].length;
      if (padding <= indent) break;
      section.push({ line, padding });
    }
    const withLines = section.filter(x => x.padding === indent + 2 && /^\s*with:\s*(?:#.*)?$/.test(x.line));
    const key = kind === 'dotnet' ? 'global-json-file' : 'node-version';
    const pattern = new RegExp(`^\\s*${key}:\\s*['"]?([^'"\\s#]+)['"]?\\s*(?:#.*)?$`);
    const withIndex = section.findIndex(x => x.padding === indent + 2 && /^\s*with:\s*(?:#.*)?$/.test(x.line));
    const inputs = [];
    if (withIndex >= 0) for (const entry of section.slice(withIndex + 1)) {
      if (entry.padding <= indent + 2) break;
      inputs.push(entry);
    }
    const values = inputs.filter(x => x.padding === indent + 4).map(x => pattern.exec(x.line)).filter(Boolean);
    const expected = kind === 'dotnet' ? 'global.json' : node;
    const overrides = kind === 'dotnet' && inputs.some(x => x.padding === indent + 4 && /^\s*dotnet-version:/.test(x.line));
    if (withLines.length !== 1 || values.length !== 1 || values[0][1] !== expected || overrides)
      errors.push(`CI setup-${kind} input differs from the pinned version`);
  }
  if (!found.dotnet || !found.node) errors.push('CI setup actions are missing or use an unsupported form');
  return errors;
}
