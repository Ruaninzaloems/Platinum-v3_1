/**
 * Set at build time by the UI pipeline (`ng build --define`) to "{build number}+{commit}", e.g. "20261120.2+311481c0e…".
 * Undefined in local builds and tests.
 */
declare const PLATINUM_UI_VERSION: string | undefined;

/** "20261120.2+311481c0e…" → "20261120.2 (311481c)"; a version without a commit is returned as is. */
export function formatBuildVersion(version: string): string {
  const plus = version.indexOf('+');
  if (plus < 0) {
    return version;
  }
  const commit = version.slice(plus + 1, plus + 8);
  return commit ? `${version.slice(0, plus)} (${commit})` : version.slice(0, plus);
}

/** The UI build shown on the login page, so a deployment can be confirmed; "local" when not built by the pipeline. */
export const UI_VERSION: string =
  typeof PLATINUM_UI_VERSION === 'string' && PLATINUM_UI_VERSION.trim()
    ? formatBuildVersion(PLATINUM_UI_VERSION.trim())
    : 'local';
