import { Component, signal } from '@angular/core';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';

import { OperationProgressPanel } from './operation-progress-panel';

@Component({
  imports: [OperationProgressPanel],
  template: `<app-operation-progress [operationId]="id()" title="Loading the opening balances" />`,
})
class Host {
  readonly id = signal('2b1f3c4d-0000-4000-8000-000000000001');
}

describe('OperationProgressPanel', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<Host>;
  let page: HTMLElement;

  beforeEach(async () => {
    vi.useFakeTimers();
    await TestBed.configureTestingModule({
      imports: [Host],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(Host);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => {
    fixture.destroy();
    vi.useRealTimers();
  });

  async function advance(ms: number): Promise<void> {
    await vi.advanceTimersByTimeAsync(ms);
    fixture.detectChanges();
  }

  it('shows nothing for a quick action', async () => {
    await advance(500);

    expect(page.textContent?.trim()).toBe('');
    http.verify();
  });

  it('polls the operation and shows the phase, counts and time left', async () => {
    await advance(1000);
    http.expectOne('/api/leave/operations/2b1f3c4d-0000-4000-8000-000000000001').flush({
      phase: 'Saving the rows',
      done: 1000,
      total: 4603,
      startedAt: '2026-11-09T19:00:00Z',
      phaseStartedAt: '2026-11-09T19:00:00Z',
      updatedAt: '2026-11-09T19:01:00Z',
    });
    fixture.detectChanges();

    expect(page.textContent).toContain('Loading the opening balances');
    expect(page.textContent).toContain('Saving the rows');
    expect(page.textContent).toContain('1,000 of 4,603 (22%)');
    expect(page.textContent).toContain('about 3:36 left in this step'); // 3,603 more at 1,000 a minute
    expect(page.textContent).toContain('Keep this page open');
  });

  it('shows an indefinite bar until the request reports a count', async () => {
    await advance(1000);
    http.expectOne(() => true).flush(null, { status: 204, statusText: 'No Content' });
    await advance(1100);

    expect(page.textContent).toContain('Starting…');
    expect(page.querySelector('mat-progress-bar')?.getAttribute('mode')).toBe('indeterminate');
  });
});
