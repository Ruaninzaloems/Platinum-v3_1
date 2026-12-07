import { Component, computed, input, output, signal } from '@angular/core';
import { MatIconModule } from '@angular/material/icon';

import { PositionOption } from './position-approvals.models';

const MAX_SHOWN = 20;

/**
 * Picks one position by description, code or ID. Shows the chosen position with a clear button, otherwise a search box
 * and up to 20 matches.
 */
@Component({
  selector: 'app-position-picker',
  imports: [MatIconModule],
  template: `
    @if (selected(); as chosen) {
      <div class="picked">
        <span class="picked-text">
          <span class="cell-strong">{{ chosen.description }}</span>
          @if (chosen.detail) {
            <span class="picked-detail">{{ chosen.detail }}</span>
          }
        </span>
        @if (!disabled()) {
          <button type="button" class="action-btn" [attr.aria-label]="'Clear ' + chosen.description" (click)="clear()">
            <mat-icon>close</mat-icon>
          </button>
        }
      </div>
    } @else {
      <input
        class="form-control"
        type="search"
        [id]="inputId()"
        [placeholder]="placeholder()"
        [disabled]="disabled()"
        [value]="search()"
        (input)="search.set($any($event.target).value)"
        autocomplete="off"
      />
      @if (search().trim()) {
        @if (matches().length) {
          <ul class="options" role="listbox" [attr.aria-label]="'Matching positions'">
            @for (option of matches(); track option.id) {
              <li>
                <button type="button" role="option" (click)="pick(option)">
                  <span class="cell-strong">{{ option.description }}</span>
                  @if (option.detail) {
                    <span class="picked-detail">{{ option.detail }}</span>
                  }
                </button>
              </li>
            }
          </ul>
        } @else {
          <span class="form-hint">No position matches.</span>
        }
      }
    }
  `,
  styles: `
    :host {
      display: block;
      position: relative;
    }
    .picked {
      display: flex;
      align-items: center;
      gap: 8px;
      padding: 6px 10px;
      border: 1px solid #e2e8f0;
      border-radius: 6px;
      background: #f8fafc;
      font-size: 13px;
    }
    .picked-text {
      display: flex;
      flex-direction: column;
      flex: 1;
      min-width: 0;
    }
    .picked-detail {
      font-size: 12px;
      color: #64748b;
    }
    .options {
      list-style: none;
      margin: 4px 0 0;
      padding: 4px 0;
      max-height: 240px;
      overflow-y: auto;
      border: 1px solid #e2e8f0;
      border-radius: 6px;
      background: #fff;
      box-shadow: 0 4px 12px rgba(15, 43, 70, 0.08);
    }
    .options button {
      display: flex;
      flex-direction: column;
      align-items: flex-start;
      width: 100%;
      padding: 6px 12px;
      border: 0;
      background: none;
      text-align: left;
      font-size: 13px;
      cursor: pointer;
    }
    .options button:hover,
    .options button:focus {
      background: #eff6ff;
    }
  `,
})
export class PositionPicker {
  readonly options = input.required<PositionOption[]>();
  readonly selectedId = input<number | null>(null);
  readonly excludeIds = input<number[]>([]);
  readonly placeholder = input('Search by position, code or ID…');
  readonly inputId = input('positionSearch');
  readonly disabled = input(false);
  readonly picked = output<PositionOption | null>();

  protected readonly search = signal('');

  protected readonly selected = computed(() => {
    const id = this.selectedId();
    return id === null ? null : (this.options().find((option) => option.id === id) ?? { id, description: `Position ${id}`, detail: null });
  });

  protected readonly matches = computed(() => {
    const term = this.search().trim().toLowerCase();
    const excluded = new Set(this.excludeIds());
    return this.options()
      .filter(
        (option) =>
          !excluded.has(option.id) &&
          (String(option.id) === term ||
            option.description.toLowerCase().includes(term) ||
            (option.detail?.toLowerCase().includes(term) ?? false)),
      )
      .slice(0, MAX_SHOWN);
  });

  protected pick(option: PositionOption): void {
    this.search.set('');
    this.picked.emit(option);
  }

  protected clear(): void {
    this.picked.emit(null);
  }
}
