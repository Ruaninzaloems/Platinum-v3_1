import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';

import { selectOption } from '../types/leave-types.testing';
import { PositionApprovalListPage } from './position-approval-list';
import { overview } from './position-approvals.testing';

describe('PositionApprovalListPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<PositionApprovalListPage>;
  let page: HTMLElement;

  async function create(data = overview()): Promise<void> {
    fixture = TestBed.createComponent(PositionApprovalListPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne('/api/leave/position-approvals').flush(data);
    await fixture.whenStable();
    fixture.detectChanges();
  }

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [PositionApprovalListPage],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http?.verify());

  const rows = () => Array.from(page.querySelectorAll<HTMLTableRowElement>('tbody tr'));

  it('lists positions with holders and Leave roles, without any Overtime column', async () => {
    await create();

    expect(rows()).toHaveLength(4);
    expect(rows()[0].textContent).toContain('Approver');
    expect(page.querySelector('thead')?.textContent).not.toContain('Overtime');
    expect(rows()[2].textContent).toContain('Andy Acting');
    expect(rows()[2].textContent).toContain('Acting for Sue Supervisor');
    expect(rows()[3].textContent).toContain('Vacant');
    expect(page.textContent).toContain('Configuration Exceptions');
  });

  it('filters by department, division, role, holder, exceptions and search', async () => {
    await create();

    selectOption(page, 'positionDepartmentFilter', 'Finance');
    fixture.detectChanges();
    expect(rows()).toHaveLength(1);
    expect(Array.from(page.querySelectorAll('#positionDivisionFilter option')).map((o) => o.textContent)).toEqual([
      'All divisions',
      'Budget',
    ]);

    selectOption(page, 'positionDepartmentFilter', 'All departments');
    selectOption(page, 'positionRoleFilter', 'Leave Recommender');
    fixture.detectChanges();
    expect(rows()).toHaveLength(1);
    expect(rows()[0].textContent).toContain('Supervisor Electrical');

    selectOption(page, 'positionRoleFilter', 'All Leave roles');
    selectOption(page, 'positionHolderFilter', 'Vacant');
    fixture.detectChanges();
    expect(rows()[0].textContent).toContain('Budget Officer');

    selectOption(page, 'positionHolderFilter', 'All holders');
    const issues = page.querySelector<HTMLInputElement>('#positionIssuesOnly')!;
    issues.checked = true;
    issues.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(rows()).toHaveLength(1);

    issues.checked = false;
    issues.dispatchEvent(new Event('change'));
    const search = page.querySelector<HTMLInputElement>('#positionSearch')!;
    search.value = 'andy';
    search.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(rows()).toHaveLength(1);
  });

  it('warns when the shared tables cannot be edited here', async () => {
    await create(overview({ canEditStructure: false, schemaProblems: ['Table dbo.Payroll_TemporaryActingAppointment was not found.'] }));

    expect(page.querySelector('[role="alert"]')?.textContent).toContain('read-only here');
    expect(page.querySelector('[role="alert"]')?.textContent).toContain('Payroll_TemporaryActingAppointment');
  });

  it('opens a position', async () => {
    await create();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    rows()[1].click();

    expect(navigate).toHaveBeenCalledWith(['/configuration/approvals/positions', 2]);
  });
});
