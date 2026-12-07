import { DatePipe } from '@angular/common';
import { Component, computed, input, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';

import { ProgressTone, RoundView, StepView, TimelineEvent, holderText, holdingText, toneClass } from './workspace.models';

const ICONS: Record<ProgressTone, string> = {
  Draft: 'edit_note',
  Pending: 'hourglass_top',
  Approved: 'check_circle',
  Declined: 'cancel',
  Cancelled: 'block',
  Exception: 'error',
  Skipped: 'redo',
  Automatic: 'smart_toy',
  Override: 'admin_panel_settings',
  Info: 'alt_route',
};

/** Routing and activation entries: shown only on request, so the timeline reads as decisions. */
const ROUTING_EVENTS = new Set(['PositionsAssigned', 'LevelActivated']);

/**
 * Read-only workflow history of a transaction: every approval round (latest first; earlier rounds were superseded by
 * an edit), the approval chain, and the timeline of decisions. Automatic events never show a person: they read
 * "System", and a transaction approved with every level skipped for the requester carries a banner saying that no
 * independent approval took place.
 */
@Component({
  selector: 'app-approval-timeline',
  imports: [DatePipe, MatIconModule],
  templateUrl: './approval-timeline.html',
})
export class ApprovalTimeline {
  readonly rounds = input.required<RoundView[]>();

  protected readonly showRouting = signal(false);
  protected readonly icons = ICONS;
  protected readonly toneClass = toneClass;
  protected readonly holding = holdingText;
  protected readonly holder = holderText;

  protected readonly hasRoutingEvents = computed(() => this.rounds().some((r) => r.timeline.some((e) => ROUTING_EVENTS.has(e.eventType))));

  protected events(round: RoundView): TimelineEvent[] {
    const all = [...round.timeline].sort((a, b) => a.id - b.id);
    return this.showRouting() ? all : all.filter((e) => !ROUTING_EVENTS.has(e.eventType));
  }

  /** The level that holds the transaction now (pending rounds only). */
  protected currentStep(round: RoundView): StepView | null {
    return round.status === 'Pending' ? (round.steps.find((s) => s.levelNo === round.currentLevelNo) ?? null) : null;
  }

  protected roundLabel(round: RoundView): string {
    const method =
      round.method === 'Configured'
        ? `Configured workflow${round.workflowName ? ` "${round.workflowName}"` : ''}${round.workflowMatch ? ` (${round.workflowMatch.toLowerCase()} match)` : ''}`
        : `Organogram, ${round.organogramLevels} level${round.organogramLevels === 1 ? '' : 's'}`;
    return `Round ${round.roundNo} · ${method}`;
  }

  protected roundStatus(round: RoundView): string {
    switch (round.status) {
      case 'Superseded':
        return 'Superseded by an edit';
      case 'Approved':
        return round.outcome === 'ApprovedAutomatically'
          ? 'Approved automatically'
          : round.outcome === 'ApprovedByMasterApprover'
            ? 'Approved by the Master Approver'
            : 'Approved';
      case 'Declined':
        return round.outcome === 'DeclinedByMasterApprover' ? 'Declined by the Master Approver' : 'Declined';
      default:
        return round.status;
    }
  }

  protected roundTone(round: RoundView): ProgressTone {
    switch (round.status) {
      case 'Approved':
        return round.outcome === 'ApprovedAutomatically' ? 'Automatic' : 'Approved';
      case 'Declined':
        return 'Declined';
      case 'Pending':
        return round.steps.some((s) => s.status === 'Unresolved' && s.levelNo === round.currentLevelNo) ? 'Exception' : 'Pending';
      default:
        return 'Cancelled';
    }
  }

  /** "Name (code)", "System (automatic)" or the user's name when they are not an employee. */
  protected actorText(event: TimelineEvent): string {
    if (event.actor) {
      return event.actor.empCode ? `${event.actor.name} (${event.actor.empCode})` : event.actor.name;
    }
    return event.actorUserName ?? 'System (automatic)';
  }

  protected isSystem(event: TimelineEvent): boolean {
    return !event.actor && !event.actorUserName;
  }

  protected stepStatusText(step: StepView): string {
    switch (step.status) {
      case 'SkippedRequester':
        return 'Skipped automatically';
      case 'SkippedByOverride':
        return 'Skipped (override)';
      case 'Unresolved':
        return 'Routing exception';
      case 'Withdrawn':
        return 'Withdrawn';
      default:
        return step.status;
    }
  }
}
