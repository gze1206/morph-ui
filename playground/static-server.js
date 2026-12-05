import { realpath } from 'node:fs/promises';
import { isAbsolute, relative, sep } from 'node:path';

export function isInside(directory, file) {
  const path = relative(directory, file);
  return path !== '' && path !== '..' && !path.startsWith('..' + sep) && !isAbsolute(path);
}

export async function realpathWithin(directory, requested) {
  const file = await realpath(requested);
  return isInside(directory, file) ? file : null;
}
