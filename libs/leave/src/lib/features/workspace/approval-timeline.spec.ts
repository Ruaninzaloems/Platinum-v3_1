import { ComponentFixture, TestBed } from '@angular/core/testing';

import { ApprovalTimeline } from './approval-timeline';
import { event, round } from './workspace.testing';

describe('ApprovalTimeline', () => {
  let fixture: ComponentFixture<ApprovalTimeline>;
  let page: HTMLElement;

  function render(rounds: ReturnType<typeof round>[]): void {
    fixture = TestBed.createComponent(ApprovalTimeline);
    fixture.componentRef.setInput('rounds', rounds);
    fixture.detectChanges();
    page = fixture.nativeElement as HTMLElement;
  }

  it('shows an automatic skip as a system event, never as a person, and says no independent approval took place', () => {
    render([
      round({
        status: 'Approved',
        outcome: 'ApprovedAutomatically',
        currentLevelNo: null,
        steps: [{ ...round().steps[0], status: 'SkippedRequester', tone: 'Automatic' }],
        timeline: [
          event(),
          event({ id: 2, eventType: 'SkippedRequester', tone: 'Automatic', title: 'Level 1 skipped automatically', actor: null, actorUserName: null, detail: 'Skipped automatically: the requester was the only eligible approver at this level.' }),
          event({ id: 3, eventType: 'TransactionApprovedAutomatically', tone: 'Automatic', title: 'Approved automatically: no independent approval', actor: null, actorUserName: null }),
        ],
      }),
    ]);

    expect(page.querySelector('.ws-banner-auto')?.textContent).toContain('no independent approval took place');
    const events = Array.from(page.querySelectorAll('.ws-event'));
    const skipped = events.find((e) => e.textContent?.includes('skipped automatically'))!;
    expect(skipped.querySelector('.ws-system')?.textContent).toContain('System (automatic)');
    expect(skipped.textContent).not.toContain('Rita Requester');
    expect(page.querySelector('.ws-chain-step')?.textContent).toContain('Skipped automatically');
  });

  it('marks the Master Approver override and the acting position', () => {
    render([
      round({
        status: 'Approved',
        outcome: 'ApprovedByMasterApprover',
        currentLevelNo: null,
        timeline: [
          event(),
          event({ id: 2, eventType: 'LevelApproved', tone: 'Approved', title: 'Recommended', actor: { employeeId: 5, empCode: null, name: 'Carla Acting' }, position: 'Supervisor (510)', isActing: true }),
          event({ id: 3, eventType: 'MasterApproverApproved', tone: 'Override', title: 'Master Approver override: approved', actor: { employeeId: 4, empCode: null, name: 'Mpho Master' }, position: 'Municipal Manager (540)', isMasterApprover: true, comment: 'Urgent' }),
        ],
      }),
    ]);

    const text = page.textContent!;
    expect(text).toContain('Approved by the Master Approver');
    expect(text).toContain('via Supervisor (510)');
    expect(page.querySelector('.ws-chip')?.textContent).toContain('Acting');
    expect(page.querySelector('.ws-chip-override')?.textContent).toContain('Master Approver');
    expect(text).toContain('"Urgent"');
  });

  it('shows who holds the pending level now, and keeps a superseded round', () => {
    render([round({ roundNo: 2 }), round({ instanceId: 8, roundNo: 1, status: 'Superseded', currentLevelNo: null })]);

    const rounds = page.querySelectorAll('.ws-round');
    expect(rounds).toHaveLength(2);
    expect(rounds[0].querySelector('.ws-event-now')?.textContent).toContain('Now with: Level 1 recommendation');
    expect(rounds[0].querySelector('.ws-event-now')?.textContent).toContain('Andile Approver (349) (acting)');
    expect(rounds[0].querySelector('.ws-chain-step .ws-chain-who')?.textContent).toContain('Andile Approver (349) (acting)');   // named on the level too
    expect(rounds[1].textContent).toContain('Superseded by an edit');
    expect(rounds[1].querySelector('.ws-event-now')).toBeNull();
  });

  it('hides routing entries until asked', () => {
    render([round({ timeline: [event(), event({ id: 2, eventType: 'PositionsAssigned', title: 'Level 1 recommendation routed', actor: null, actorUserName: null })] })]);

    expect(page.textContent).not.toContain('routed');
    page.querySelector<HTMLInputElement>('.ws-toggle input')!.click();
    fixture.detectChanges();
    expect(page.textContent).toContain('Level 1 recommendation routed');
  });

  it('says when nothing was submitted yet', () => {
    render([]);
    expect(page.textContent).toContain('Not submitted for approval yet');
  });
});
