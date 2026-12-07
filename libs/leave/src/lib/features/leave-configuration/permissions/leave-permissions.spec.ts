import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MATERIAL_ANIMATIONS } from '@angular/material/core';
import { provideRouter } from '@angular/router';

import { LeavePermissionsPage } from './leave-permissions';
import { PermissionMatrix } from './leave-permissions.models';

const MATRIX: PermissionMatrix = {
  permissions: [
    { id: 3305, name: 'Platinum Leave - Capture Leave (HR)', description: null, enabled: true },
    { id: 3308, name: 'Platinum Leave - Leave Calendar', description: null, enabled: true },
    { id: 3312, name: 'Platinum Leave - Leave Permissions', description: null, enabled: true },
  ],
  roles: [
    { roleId: 1, description: 'Administrator Full', enabled: true, userCount: 3, granted: [3312] },
    { roleId: 20, description: 'HR Clerk', enabled: true, userCount: 5, granted: [3305] },
    { roleId: 30, description: 'Old Role', enabled: false, userCount: 0, granted: [3308] },
  ],
};

describe('LeavePermissionsPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<LeavePermissionsPage>;
  let page: HTMLElement;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [LeavePermissionsPage],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([]),
        { provide: MATERIAL_ANIMATIONS, useValue: { animationsDisabled: true } },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(LeavePermissionsPage);
    page = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne('/api/leave/permissions').flush(MATRIX);
    await fixture.whenStable();
    fixture.detectChanges();
  });

  afterEach(() => {
    http.match('/api/auth/session').forEach((request) =>
      request.flush({ authenticated: true, user: { userId: 1 }, permissions: [] }),
    );
    http.verify();
  });

  function box(role: string, permission: string): HTMLInputElement {
    return page.querySelector<HTMLInputElement>(`input[aria-label="${permission} for ${role}"]`)!;
  }

  function button(text: string): HTMLButtonElement {
    return [...page.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent?.includes(text))!;
  }

  it('shows each role with its Leave permissions ticked', () => {
    expect(box('HR Clerk', 'Capture Leave (HR)').checked).toBe(true);
    expect(box('HR Clerk', 'Leave Calendar').checked).toBe(false);
    expect(box('Administrator Full', 'Leave Permissions').checked).toBe(true);
    expect(button('Save').disabled).toBe(true);
  });

  it('saves only the changed roles with what the page loaded', async () => {
    box('HR Clerk', 'Leave Calendar').click();
    fixture.detectChanges();

    expect(page.textContent).toContain('1 role changed');
    button('Save').click();

    const request = http.expectOne({ method: 'PUT', url: '/api/leave/permissions' });
    expect(request.request.body).toEqual({ roles: [{ roleId: 20, expected: [3305], granted: [3305, 3308] }] });
    request.flush({
      ...MATRIX,
      roles: MATRIX.roles.map((role) => (role.roleId === 20 ? { ...role, granted: [3305, 3308] } : role)),
    });
    await fixture.whenStable();
    fixture.detectChanges();

    expect(button('Save').disabled).toBe(true);
    http.expectOne('/api/auth/session').flush({ authenticated: true, user: { userId: 1 }, permissions: [] });
  });

  it('unticking a change again leaves nothing to save', () => {
    box('HR Clerk', 'Leave Calendar').click();
    box('HR Clerk', 'Leave Calendar').click();
    fixture.detectChanges();

    expect(button('Save').disabled).toBe(true);
  });

  it('offers a reload when someone else changed the role meanwhile', async () => {
    box('HR Clerk', 'Leave Calendar').click();
    fixture.detectChanges();
    button('Save').click();
    http
      .expectOne({ method: 'PUT', url: '/api/leave/permissions' })
      .flush({ title: 'The Leave permissions of the role "HR Clerk" were changed meanwhile.' }, { status: 409, statusText: 'Conflict' });
    await fixture.whenStable();
    fixture.detectChanges();

    const popup = document.querySelector<HTMLElement>('app-message-dialog')!;
    expect(popup.textContent).toContain('changed meanwhile');
    [...popup.querySelectorAll<HTMLButtonElement>('button')].find((b) => b.textContent?.includes('Reload'))!.click();
    await fixture.whenStable();
    http.expectOne('/api/leave/permissions').flush(MATRIX);
  });

  it('hides disabled roles without Leave permissions, and only allows removing grants from disabled roles', () => {
    page.querySelector<HTMLInputElement>('.inline-check input')!.click();
    fixture.detectChanges();

    expect(box('Old Role', 'Leave Calendar').disabled).toBe(false);
    expect(box('Old Role', 'Capture Leave (HR)').disabled).toBe(true);
  });
});
