// Internal capability snapshot helper shared by the experimental JavaScript backends.
export function isValidCapabilityName(name) {
  if (typeof name !== 'string' || name.length === 0 || name.length > 128) return false;
  const parts = name.split('.');
  if (!((parts[0] === 'morph' && parts.length >= 2) || (parts[0] === 'ext' && parts.length >= 3))) return false;
  return parts.every(part => /^[a-z](?:[a-z0-9-]*[a-z0-9])?$/.test(part));
}

// Preserve deferred failures so document validation and first-failure ordering stay observable.
export function captureRequirements(required) {
  if (required === undefined) return [];
  if (required === null) return null;
  const captured = [];
  try {
    if (!Array.isArray(required)) return required;
    for (const capability of required) {
      let name, version;
      try {
        name = capability?.name;
        if (!isValidCapabilityName(name)) { captured.push({ name }); break; }
        version = capability?.version;
        captured.push({ name, version });
        if (typeof version !== 'number' || !Number.isInteger(version) || version < -2147483648 || version > 2147483647 || version <= 0) break;
      } catch (error) {
        captured.push({ get name() { throw error; } });
        break;
      }
    }
  } catch (error) { captured.push({ get name() { throw error; } }); }
  return captured;
}
