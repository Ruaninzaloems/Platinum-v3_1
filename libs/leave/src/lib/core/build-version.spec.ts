import { UI_VERSION, formatBuildVersion } from './build-version';

describe('build version', () => {
  it('shows the build number and the short commit', () => {
    expect(formatBuildVersion('20261120.2+311481c0e9a7b6')).toBe('20261120.2 (311481c)');
  });

  it('keeps a version without a commit as it is', () => {
    expect(formatBuildVersion('20261120.2')).toBe('20261120.2');
    expect(formatBuildVersion('20261120.2+')).toBe('20261120.2');
  });

  it('is "local" when the pipeline did not set it', () => {
    expect(UI_VERSION).toBe('local');
  });
});
