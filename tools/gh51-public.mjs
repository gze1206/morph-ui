import {homedir, userInfo} from 'node:os';

// The repository is public: plans, evidence and summaries must not name the local user or home directory.
const escape = text => text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

export function currentGh51Privacy() {
  let user = null;
  try { user = userInfo().username; } catch {}
  return {home: homedir(), user};
}

// Finds the local home directory (as written, JSON-escaped or with forward slashes), the user name as a word of its own
// (a path segment, `alice-work`, `ALICE-PC`; names shorter than four characters only as a path segment) and any per-user
// directory (C:\Users\..., /home/..., /Users/...).
export function gh51PrivatePaths(text, privacy = currentGh51Privacy()) {
  const unescaped = String(text).replace(/\\\\/g, '\\');
  const folded = unescaped.replace(/\//g, '\\').toLowerCase();
  const findings = [];
  const home = privacy.home ? privacy.home.replace(/\//g, '\\').toLowerCase() : '';
  if (home && folded.includes(home)) findings.push({kind: 'home directory', match: privacy.home});
  const user = privacy.user?.toLowerCase();
  if (user && user.length > 1 && new RegExp(`(^|\\\\)${escape(user)}(\\\\|$)`, 'm').test(folded)) findings.push({kind: 'user name path segment', match: privacy.user});
  if (user && user.length >= 4 && new RegExp(`(^|[^a-z0-9])${escape(user)}([^a-z0-9]|$)`, 'm').test(folded)) findings.push({kind: 'user name', match: privacy.user});
  for (const match of folded.matchAll(/(?:^|[^a-z0-9_])((?:[a-z]:)?\\(?:users|home)\\[^\\\s"'`]+)/gm)) findings.push({kind: 'user directory', match: match[1]});
  return findings;
}

// The same text with JSON unicode escapes (\u005c, also escaped again) and percent encoding (%5C) decoded.
function decodedVariants(text) {
  const unicode = value => value.replace(/\\+u([0-9a-fA-F]{4})/g, (_, hex) => String.fromCharCode(parseInt(hex, 16)));
  const percent = value => value.replace(/(?:%[0-9a-fA-F]{2})+/g, run => { try { return decodeURIComponent(run); } catch { return run; } });
  return [...new Set([text, unicode(text), percent(text), percent(unicode(text)), unicode(percent(text))])];
}

// String values that may hold base64, whatever the field is called; JSON-escaped line breaks and whitespace are ignored.
function base64Values(text) {
  const values = [];
  for (const [, key, literal] of String(text).matchAll(/(?:"((?:[^"\\]|\\.)*)"\s*:\s*)?"((?:[^"\\]|\\.)*)"/g)) {
    const value = literal.replace(/\\[rn]|\s/g, '');
    if (value.length >= 16 && value.length % 4 === 0 && /^[A-Za-z0-9+/]+={0,2}$/.test(value)) values.push({field: key ?? 'base64', value});
  }
  for (const [value] of String(text).matchAll(/(?<![A-Za-z0-9+/])[A-Za-z0-9+/]{16,}={0,2}(?![A-Za-z0-9+/=])/g)) {
    if (value.length % 4 === 0) values.push({field: 'base64', value});
  }
  return values;
}

function scan(text, privacy) {
  return decodedVariants(String(text)).flatMap(variant => gh51PrivatePaths(variant, privacy));
}

// Scans a plan, evidence or summary text: as written, decoded, and inside base64 values read as UTF-8 and UTF-16LE.
export function gh51PublicFindings(text, privacy = currentGh51Privacy()) {
  const findings = scan(text, privacy);
  const seen = new Set();
  for (const {field, value} of base64Values(text)) {
    if (seen.has(value)) continue;
    seen.add(value);
    const bytes = Buffer.from(value, 'base64');
    for (const encoding of bytes.length % 2 === 0 ? ['utf8', 'utf16le'] : ['utf8']) {
      for (const finding of scan(bytes.toString(encoding), privacy)) findings.push({...finding, field, encoding});
    }
  }
  return findings;
}

// For an error message or log: kinds and a count, never the matched text.
export function describeGh51Findings(findings) {
  return `${findings.length} finding(s): ${[...new Set(findings.map(x => x.kind))].join(', ')}`;
}
