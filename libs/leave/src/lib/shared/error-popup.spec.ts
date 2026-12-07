import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { MatDialog } from '@angular/material/dialog';
import { Subject } from 'rxjs';

import { ErrorPopup, MessageDialogResult } from './error-popup';

@Component({
  imports: [ErrorPopup],
  template: `<app-error-popup
    [message]="error()"
    title="Export failed"
    [canReload]="conflict()"
    (reload)="reloads = reloads + 1"
    (dismissed)="error.set(null)"
  />`,
})
class Host {
  readonly error = signal<string | null>(null);
  readonly conflict = signal(false);
  reloads = 0;
}

describe('ErrorPopup', () => {
  let closed: Subject<MessageDialogResult | undefined>;
  let open: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    closed = new Subject();
    open = vi.fn(() => ({ afterClosed: () => closed }));
    TestBed.configureTestingModule({ providers: [{ provide: MatDialog, useValue: { open } }] });
  });

  function host() {
    const fixture = TestBed.createComponent(Host);
    fixture.detectChanges();
    return fixture;
  }

  it('opens nothing while there is no message', () => {
    host();
    expect(open).not.toHaveBeenCalled();
  });

  it('opens a pop-up with the message and title, and clears the message when closed', () => {
    const fixture = host();
    fixture.componentInstance.error.set('The file could not be created.');
    fixture.detectChanges();

    expect(open).toHaveBeenCalledTimes(1);
    expect(open.mock.calls[0][1].data).toEqual({
      title: 'Export failed',
      message: 'The file could not be created.',
      isError: true,
      canReload: false,
    });

    closed.next('ok');
    expect(fixture.componentInstance.error()).toBeNull();
    expect(fixture.componentInstance.reloads).toBe(0);
  });

  it('shows the same message again when the action fails again', () => {
    const fixture = host();
    fixture.componentInstance.error.set('Refused.');
    fixture.detectChanges();
    closed.next('ok');
    fixture.detectChanges();

    fixture.componentInstance.error.set('Refused.');
    fixture.detectChanges();

    expect(open).toHaveBeenCalledTimes(2);
  });

  it('reports nothing to a page that was left while the pop-up was open', () => {
    const fixture = host();
    fixture.componentInstance.error.set('Refused.');
    fixture.detectChanges();
    fixture.destroy();

    expect(() => closed.next('reload')).not.toThrow();
    expect(fixture.componentInstance.reloads).toBe(0);
  });

  it('offers Reload for a conflict and reports it', () => {
    const fixture = host();
    fixture.componentInstance.conflict.set(true);
    fixture.componentInstance.error.set('Changed by someone else.');
    fixture.detectChanges();

    expect(open.mock.calls[0][1].data.canReload).toBe(true);
    closed.next('reload');
    expect(fixture.componentInstance.reloads).toBe(1);
  });
});
