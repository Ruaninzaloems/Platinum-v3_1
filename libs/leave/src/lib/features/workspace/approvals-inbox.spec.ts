import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideNativeDateAdapter } from '@angular/material/core';
import { provideRouter } from '@angular/router';

import { ApprovalsInboxPage } from './approvals-inbox';
import { capabilities, inbox, listItem } from './workspace.testing';

describe('ApprovalsInboxPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<ApprovalsInboxPage>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [ApprovalsInboxPage],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), provideNativeDateAdapter()],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(ApprovalsInboxPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  async function load(view: ReturnType<typeof inbox>, team = { members: [], requests: [] as ReturnType<typeof listItem>[] }): Promise<void> {
    http.expectOne('/api/leave/workspace/inbox').flush(view);
    http.expectOne('/api/leave/workspace/team').flush(team);
    await fixture.whenStable();
    fixture.detectChanges();
  }

  function tabs(): string[] {
    return Array.from(page.querySelectorAll('.ws-tab')).map((t) => t.textContent!.trim());
  }

  function rows(): HTMLTableRowElement[] {
    return Array.from(page.querySelectorAll<HTMLTableRowElement>('tbody tr'));
  }

  it('lists only what awaits the user first, marked as their action, and the view-only items separately', async () => {
    await load(inbox());

    expect(tabs()).toEqual(['Awaiting my action 1', 'View only 1']);
    expect(rows()).toHaveLength(1);
    expect(rows()[0].textContent).toContain('Thabo Team');
    expect(rows()[0].querySelector('.ws-chip-action')?.textContent).toContain('Your action');

    (page.querySelectorAll<HTMLButtonElement>('.ws-tab')[1]).click();
    fixture.detectChanges();
    expect(rows()[0].textContent).toContain('LA-129');
    expect(rows()[0].textContent).toContain('View only');
  });

  it('shows the override list only to the Master Approver, and the team and exceptions tabs only when available', async () => {
    await load(
      inbox({
        capabilities: capabilities({ isMasterApprover: true, hasTeam: true, isLeaveSetup: true }),
        items: [listItem({ relation: 'Override' })],
        exceptions: [{ transaction: listItem({ relation: 'Override' }), kind: 'RoutingException', message: 'No eligible Leave Approver above Supervisor (510).', positionIds: [] }],
      }),
      { members: [], requests: [listItem({ status: 'Approved', employee: { employeeId: 7, empCode: null, name: 'Team Member' } })] },
    );

    expect(tabs()).toEqual(['Awaiting my action 0', 'All outstanding (override) 1', 'My team 1', 'Exceptions 1']);
    (page.querySelectorAll<HTMLButtonElement>('.ws-tab')[3]).click();
    fixture.detectChanges();
    expect(rows()[0].textContent).toContain('No eligible Leave Approver');
  });

  it('filters by transaction type and search text', async () => {
    await load(inbox({ items: [listItem({ relation: 'Action' }), listItem({ id: 48, documentNumber: 'LR-48', relation: 'Action', employee: { employeeId: 9, empCode: 'E009', name: 'Other Person' } })] }));
    expect(rows()).toHaveLength(2);

    const search = page.querySelector<HTMLInputElement>('input[type="search"]')!;
    search.value = 'other';
    search.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(rows()).toHaveLength(1);

    const type = page.querySelector<HTMLSelectElement>('select[aria-label="Transaction type"]')!;
    type.value = 'Encashment';
    type.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(page.textContent).toContain('Nothing is waiting for your approval.');
  });
});
