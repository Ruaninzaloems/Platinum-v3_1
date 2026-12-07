import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { SystemStatus } from './system-status.service';
import { SystemStatusPage } from './system-status';

describe('SystemStatusPage', () => {
  let http: HttpTestingController;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [SystemStatusPage],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('shows the database connection reported by the API', async () => {
    const fixture = TestBed.createComponent(SystemStatusPage);
    fixture.detectChanges();

    const response: SystemStatus = {
      application: 'Platinum Leave',
      version: '1.0.0',
      environment: 'Development',
      database: { provider: 'SqlServer', connected: true, databaseName: 'EMS_DEV', serverVersion: '16.00', error: null },
    };
    http.expectOne('/api/system/status').flush(response);
    await fixture.whenStable();

    const text = (fixture.nativeElement as HTMLElement).textContent;
    expect(text).toContain('Connected to EMS_DEV');
    expect(text).toContain('SqlServer');
  });
});
