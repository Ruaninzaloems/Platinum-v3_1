import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { PositionExceptionsPage } from './position-exceptions';

describe('PositionExceptionsPage', () => {
  it('lists errors and warnings with links to their positions', async () => {
    await TestBed.configureTestingModule({
      imports: [PositionExceptionsPage],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])],
    }).compileComponents();
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(PositionExceptionsPage);
    const page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();

    http.expectOne('/api/leave/position-approvals/exceptions').flush({
      today: '2026-10-26',
      canEditStructure: true,
      schemaProblems: [],
      exceptions: [
        {
          code: 'MultipleSuperiors',
          severity: 'Error',
          positions: [{ id: 3, description: 'Supervisor (3)' }],
          message: 'Supervisor (3) reports to both Manager (2) and Director (1) from 26/10/2026.',
        },
        {
          code: 'LeaveChangeNotPresent',
          severity: 'Warning',
          positions: [{ id: 2, description: 'Manager (2)' }],
          message: 'The reporting line ... is no longer as Leave saved it.',
        },
      ],
    });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.textContent).toContain('1 errors');
    expect(page.textContent).toContain('1 warnings');
    expect(page.querySelectorAll('.issue-list li')).toHaveLength(2);
    expect(page.querySelector('.issue-list a')?.getAttribute('href')).toBe('/configuration/approvals/positions/3');
    http.verify();
  });
});
