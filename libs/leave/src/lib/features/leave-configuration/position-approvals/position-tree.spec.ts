import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { holder, listItem, overview } from './position-approvals.testing';
import { PositionTreePage } from './position-tree';

describe('PositionTreePage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<PositionTreePage>;
  let page: HTMLElement;

  // Director (1, Approver) › Manager (2, Recommender) › Supervisor (3) › Worker (4); Clerk (5) under Director;
  // Officer (6) reports to a vacant post (7) at the top. Position 9 is in no reporting line.
  const positions = [
    listItem({ id: 1, description: 'Director (1)', superiorPositionId: null, isLeaveApprover: true }),
    listItem({ id: 2, description: 'Manager (2)', superiorPositionId: 1, isLeaveRecommender: true }),
    listItem({ id: 3, description: 'Supervisor (3)', superiorPositionId: 2, holder: holder({ employeeId: 30, employeeName: 'Sue' }) }),
    listItem({ id: 4, description: 'Worker (4)', superiorPositionId: 3, holder: holder({ employeeId: 40, employeeName: 'Will' }) }),
    listItem({ id: 5, description: 'Clerk (5)', superiorPositionId: 1, holder: holder({ employeeId: 50, employeeName: 'Cleo' }) }),
    listItem({ id: 7, description: 'Vacant Head (7)', superiorPositionId: null, holder: holder({ employeeId: null, employeeName: null, isVacant: true }) }),
    listItem({ id: 6, description: 'Officer (6)', superiorPositionId: 7, holder: holder({ employeeId: 60, employeeName: 'Otto' }) }),
    listItem({ id: 9, description: 'Loner (9)', superiorPositionId: null }),
  ];

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [PositionTreePage],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(PositionTreePage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne('/api/leave/position-approvals').flush(overview({ positions }));
    await fixture.whenStable();
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  const names = () => Array.from(page.querySelectorAll('.tree-row .name')).map((n) => n.textContent?.trim());

  function click(label: string): void {
    Array.from(page.querySelectorAll<HTMLButtonElement>('button')).find((b) => b.textContent?.trim() === label)!.click();
    fixture.detectChanges();
  }

  it('shows the top two levels with holders, Leave roles and summary counts', () => {
    expect(names()).toEqual(['Director (1)', 'Clerk (5)', 'Manager (2)', 'Vacant Head (7)', 'Officer (6)']);
    expect(page.textContent).toContain('positions not in any reporting line');
    expect(page.querySelector('.tree-row .tag-app')?.textContent).toBe('APP');
    expect(page.textContent).toContain('missing recommender');
  });

  it('expands and collapses everything', () => {
    click('Expand all');
    expect(names()).toContain('Worker (4)');

    click('Collapse all');
    expect(names()).toEqual(['Director (1)', 'Vacant Head (7)']);
  });

  it('shows only the gaps with the positions above them', () => {
    click('Gaps only');

    // Only the Manager recommends. Worker (via Supervisor › Manager › Director) has a full chain; Clerk (under the
    // Director) and Officer (under a vacant post) have no recommender above them.
    expect(names()).toContain('Officer (6)');
    expect(names()).toContain('Clerk (5)');
    expect(names()).not.toContain('Worker (4)');
    expect(page.querySelectorAll('.tree-row.gap-recommender').length).toBeGreaterThan(0);
  });

  it('filters by name and keeps the positions above the match', () => {
    const input = page.querySelector<HTMLInputElement>('#treeFilter')!;
    input.value = 'will';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    expect(names()).toEqual(['Director (1)', 'Manager (2)', 'Supervisor (3)', 'Worker (4)']);
  });

  it('shows the holder employee ID and filters by it', () => {
    const clerk = Array.from(page.querySelectorAll('.tree-row')).find((row) => row.textContent?.includes('Clerk (5)'))!;
    expect(clerk.querySelector('.chip-holder .eid')?.textContent?.trim()).toBe('50');

    const input = page.querySelector<HTMLInputElement>('#treeFilter')!;
    input.value = '40';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    expect(names()).toEqual(['Director (1)', 'Manager (2)', 'Supervisor (3)', 'Worker (4)']);
  });
});
