import { Component, OnInit, ChangeDetectorRef, ChangeDetectionStrategy } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { ApiService } from '../../../core/services/api.service';
import { RebateType, RebateProjection, ServiceCategory, FinancialYear, AuditTrailEntry } from '../../../core/models/budget.models';

// BILB5/6/30/32/38: Separate indigent vs other rebate views and approval workflows.
@Component({
  selector: 'app-rebates-page',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [CommonModule, FormsModule, MatIconModule, MatButtonModule],
  template: `
    <div class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title">Rebate Management</h1>
          <p class="page-subtitle">Indigent & other rebate projections with separate approval workflows (BILB5, BILB6, BILB23, BILB24, BILB30, BILB32, BILB38)</p>
        </div>
        <div class="header-actions">
          <button class="btn-secondary" (click)="showCalcDialog = true">
            <mat-icon>calculate</mat-icon> Calculate Rebates
          </button>
          <button class="btn-primary" (click)="showCreateDialog = true">
            <mat-icon>add</mat-icon> New Rebate Type
          </button>
        </div>
      </div>

      <div class="kpi-row">
        <div class="kpi-card" *ngFor="let kpi of kpiCards">
          <div class="kpi-icon-wrap" [ngClass]="kpi.colorClass"><mat-icon>{{kpi.icon}}</mat-icon></div>
          <div class="kpi-content">
            <div class="kpi-label">{{kpi.label}}</div>
            <div class="kpi-value">{{kpi.value}}</div>
            <div class="kpi-sub">{{kpi.subtitle}}</div>
          </div>
        </div>
      </div>

      <!-- Rebate Types -->
      <div class="card-container">
        <div class="card-title-bar"><h2><mat-icon>discount</mat-icon> Rebate Types</h2></div>
        <div class="card-body" *ngIf="rebateTypes.length; else noTypes">
          <table class="data-table">
            <thead>
              <tr>
                <th>Rebate Name</th>
                <th>Category</th>
                <th>Service</th>
                <th class="text-right">Rebate %</th>
                <th class="text-right">Fixed Amount</th>
                <th>Status</th>
              </tr>
            </thead>
            <tbody>
              <tr *ngFor="let r of rebateTypes">
                <td class="fw-600">{{r.name}}</td>
                <td><span class="cat-badge" [ngClass]="'cat-' + r.category.toLowerCase()">{{r.category}}</span></td>
                <td>{{r.serviceCategoryName || 'All Services'}}</td>
                <td class="text-right mono">{{r.rebatePercent | number:'1.1-1'}}%</td>
                <td class="text-right mono">{{r.fixedAmount ? 'R ' + (r.fixedAmount | number:'1.2-2') : '-'}}</td>
                <td><span class="status-badge" [ngClass]="r.isActive ? 'status-approved' : 'status-draft'">{{r.isActive ? 'Active' : 'Inactive'}}</span></td>
              </tr>
            </tbody>
          </table>
        </div>
        <ng-template #noTypes><div class="empty-state"><mat-icon>info_outline</mat-icon><p>No rebate types defined</p></div></ng-template>
      </div>

      <!-- Tab Selector: BILB30/38 split -->
      <div class="tab-bar">
        <button class="tab-btn" [ngClass]="activeTab === 'indigent' ? 'tab-active' : ''" (click)="setTab('indigent')">
          <mat-icon>volunteer_activism</mat-icon> Indigent Rebates (BILB23, BILB30, BILB5)
        </button>
        <button class="tab-btn" [ngClass]="activeTab === 'other' ? 'tab-active' : ''" (click)="setTab('other')">
          <mat-icon>category</mat-icon> Other Rebates (BILB24, BILB32, BILB6)
        </button>
      </div>

      <!-- BILB30/38: Indigent projections -->
      <div class="card-container" *ngIf="activeTab === 'indigent'">
        <div class="card-title-bar">
          <h2><mat-icon>volunteer_activism</mat-icon> Indigent Rebate Projections (BILB30)</h2>
          <div class="title-actions">
            <span class="record-count">{{indigentProjections.length}} projections</span>
            <button class="btn-secondary btn-sm" *ngIf="hasIndigentSubmitted" (click)="approveAllIndigent()" [disabled]="saving">
              <mat-icon>check_circle</mat-icon> Approve All Submitted
            </button>
          </div>
        </div>
        <div class="card-body" *ngIf="indigentProjections.length; else noIndigent">
          <div class="grap-notice">
            <mat-icon>info</mat-icon>
            <span>Indigent rebates are policy-based reductions that reduce gross revenue (Guardrail B.7 / GRAP 9). They are not netted against expenditure.</span>
          </div>
          <table class="data-table">
            <thead>
              <tr>
                <th>Rebate Type</th>
                <th>Service</th>
                <th class="text-right">Eligible</th>
                <th class="text-right">Uptake %</th>
                <th class="text-right">Year 1</th>
                <th class="text-right">Year 2</th>
                <th class="text-right">Year 3</th>
                <th>Status</th>
                <th>Actions</th>
              </tr>
            </thead>
            <tbody>
              <tr *ngFor="let rp of indigentProjections" (click)="toggleRebateExpand(rp.id)" style="cursor:pointer">
                <td class="fw-600">{{rp.rebateTypeName}}</td>
                <td>{{rp.serviceCategoryName || 'All'}}</td>
                <td class="text-right mono">{{rp.eligibleCount | number}}</td>
                <td class="text-right mono">{{rp.projectedUptakePercent | number:'1.0-0'}}%</td>
                <td class="text-right mono">{{formatCurrency(rp.year1Amount)}}</td>
                <td class="text-right mono">{{formatCurrency(rp.year2Amount)}}</td>
                <td class="text-right mono">{{formatCurrency(rp.year3Amount)}}</td>
                <td><span class="status-badge" [ngClass]="statusClass(rp.status)">{{rp.status}}</span></td>
                <td>
                  <div class="action-btns">
                    <button class="btn-icon" *ngIf="rp.status === 'Draft'" (click)="submitProjection(rp.id); $event.stopPropagation()" title="Submit for Approval (BILB5)"><mat-icon>send</mat-icon></button>
                    <button class="btn-icon btn-approve" *ngIf="rp.status === 'Submitted'" (click)="approveProjection(rp.id); $event.stopPropagation()" title="Approve (BILB5)"><mat-icon>check_circle</mat-icon></button>
                    <button class="btn-icon btn-return" *ngIf="rp.status === 'Submitted'" (click)="returnProjection(rp.id); $event.stopPropagation()" title="Return for Correction"><mat-icon>undo</mat-icon></button>
                  </div>
                </td>
              </tr>
              <tr class="total-row">
                <td class="fw-600" colspan="4">TOTAL — INDIGENT</td>
                <td class="text-right mono fw-600">{{formatCurrency(indigentY1)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(indigentY2)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(indigentY3)}}</td>
                <td colspan="2"></td>
              </tr>
            </tbody>
          </table>
        </div>
          <div class="audit-section" *ngIf="expandedRebateId">
            <h3><mat-icon>history</mat-icon> Audit History</h3>
            <div class="audit-loading" *ngIf="auditLoading"><mat-icon>hourglass_empty</mat-icon> Loading…</div>
            <div class="audit-empty" *ngIf="!auditLoading && !rebateAuditHistory.length">No audit entries found.</div>
            <table class="audit-table" *ngIf="!auditLoading && rebateAuditHistory.length">
              <thead>
                <tr>
                  <th>Action</th>
                  <th>Actor</th>
                  <th>Timestamp</th>
                  <th>Details</th>
                </tr>
              </thead>
              <tbody>
                <tr *ngFor="let e of rebateAuditHistory" [ngClass]="{'audit-return': e.action === 'ReturnedForCorrection'}">
                  <td><span class="audit-action" [ngClass]="'audit-' + e.action.toLowerCase()">{{e.action}}</span></td>
                  <td class="fw-600">{{e.userName}}</td>
                  <td class="mono audit-ts">{{e.timestamp | date:'dd MMM yyyy HH:mm'}}</td>
                  <td class="audit-details">{{e.details || '—'}}</td>
                </tr>
              </tbody>
            </table>
          </div>
        <ng-template #noIndigent><div class="empty-state"><mat-icon>info_outline</mat-icon><p>No indigent rebate projections. Click "Calculate Rebates" to generate.</p></div></ng-template>
      </div>

      <!-- BILB32/38: Other rebates -->
      <div class="card-container" *ngIf="activeTab === 'other'">
        <div class="card-title-bar">
          <h2><mat-icon>category</mat-icon> Other Rebate Projections (BILB32)</h2>
          <div class="title-actions">
            <span class="record-count">{{otherProjections.length}} projections</span>
            <button class="btn-secondary btn-sm" *ngIf="hasOtherSubmitted" (click)="approveAllOther()" [disabled]="saving">
              <mat-icon>check_circle</mat-icon> Approve All Submitted
            </button>
          </div>
        </div>
        <div class="card-body" *ngIf="otherProjections.length; else noOther">
          <table class="data-table">
            <thead>
              <tr>
                <th>Rebate Type</th>
                <th>Category</th>
                <th>Service</th>
                <th class="text-right">Eligible</th>
                <th class="text-right">Uptake %</th>
                <th class="text-right">Year 1</th>
                <th class="text-right">Year 2</th>
                <th class="text-right">Year 3</th>
                <th>Status</th>
                <th>Actions</th>
              </tr>
            </thead>
            <tbody>
              <tr *ngFor="let rp of otherProjections" (click)="toggleRebateExpand(rp.id)" style="cursor:pointer">
                <td class="fw-600">{{rp.rebateTypeName}}</td>
                <td><span class="cat-badge" [ngClass]="'cat-' + rp.rebateCategory.toLowerCase()">{{rp.rebateCategory}}</span></td>
                <td>{{rp.serviceCategoryName || 'All'}}</td>
                <td class="text-right mono">{{rp.eligibleCount | number}}</td>
                <td class="text-right mono">{{rp.projectedUptakePercent | number:'1.0-0'}}%</td>
                <td class="text-right mono">{{formatCurrency(rp.year1Amount)}}</td>
                <td class="text-right mono">{{formatCurrency(rp.year2Amount)}}</td>
                <td class="text-right mono">{{formatCurrency(rp.year3Amount)}}</td>
                <td><span class="status-badge" [ngClass]="statusClass(rp.status)">{{rp.status}}</span></td>
                <td>
                  <div class="action-btns">
                    <button class="btn-icon" *ngIf="rp.status === 'Draft'" (click)="submitProjection(rp.id); $event.stopPropagation()" title="Submit (BILB6)"><mat-icon>send</mat-icon></button>
                    <button class="btn-icon btn-approve" *ngIf="rp.status === 'Submitted'" (click)="approveProjection(rp.id); $event.stopPropagation()" title="Approve (BILB6)"><mat-icon>check_circle</mat-icon></button>
                    <button class="btn-icon btn-return" *ngIf="rp.status === 'Submitted'" (click)="returnProjection(rp.id); $event.stopPropagation()" title="Return for Correction"><mat-icon>undo</mat-icon></button>
                  </div>
                </td>
              </tr>
              <tr class="total-row">
                <td class="fw-600" colspan="5">TOTAL — OTHER</td>
                <td class="text-right mono fw-600">{{formatCurrency(otherY1)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(otherY2)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(otherY3)}}</td>
                <td colspan="2"></td>
              </tr>
            </tbody>
          </table>
        </div>
          <div class="audit-section" *ngIf="expandedRebateId">
            <h3><mat-icon>history</mat-icon> Audit History</h3>
            <div class="audit-loading" *ngIf="auditLoading"><mat-icon>hourglass_empty</mat-icon> Loading…</div>
            <div class="audit-empty" *ngIf="!auditLoading && !rebateAuditHistory.length">No audit entries found.</div>
            <table class="audit-table" *ngIf="!auditLoading && rebateAuditHistory.length">
              <thead>
                <tr>
                  <th>Action</th>
                  <th>Actor</th>
                  <th>Timestamp</th>
                  <th>Details</th>
                </tr>
              </thead>
              <tbody>
                <tr *ngFor="let e of rebateAuditHistory" [ngClass]="{'audit-return': e.action === 'ReturnedForCorrection'}">
                  <td><span class="audit-action" [ngClass]="'audit-' + e.action.toLowerCase()">{{e.action}}</span></td>
                  <td class="fw-600">{{e.userName}}</td>
                  <td class="mono audit-ts">{{e.timestamp | date:'dd MMM yyyy HH:mm'}}</td>
                  <td class="audit-details">{{e.details || '—'}}</td>
                </tr>
              </tbody>
            </table>
          </div>
        <ng-template #noOther><div class="empty-state"><mat-icon>info_outline</mat-icon><p>No other rebate projections. Click "Calculate Rebates" to generate.</p></div></ng-template>
      </div>

      <!-- CREATE REBATE TYPE DIALOG -->
      <div class="dialog-overlay" *ngIf="showCreateDialog" (click)="showCreateDialog = false">
        <div class="dialog-panel" (click)="$event.stopPropagation()">
          <div class="dialog-header">
            <h2>New Rebate Type</h2>
            <button class="btn-icon" (click)="showCreateDialog = false"><mat-icon>close</mat-icon></button>
          </div>
          <div class="dialog-body">
            <p class="dialog-desc">Rebate eligibility and amounts are data-driven from this record (Guardrail D.16). No hardcoded percentages apply.</p>
            <div class="form-grid">
              <div class="form-group full-width"><label>Name</label><input [(ngModel)]="createForm.name" placeholder="e.g. Indigent Subsidy — Water"></div>
              <div class="form-group">
                <label>Category</label>
                <select [(ngModel)]="createForm.category">
                  <option value="Indigent">Indigent (BILB23/BILB5)</option>
                  <option value="SeniorCitizen">Senior Citizen</option>
                  <option value="EarlyPayment">Early Payment</option>
                  <option value="Other">Other (BILB24/BILB6)</option>
                </select>
              </div>
              <div class="form-group">
                <label>Service (optional)</label>
                <select [(ngModel)]="createForm.serviceCategoryId">
                  <option [ngValue]="null">All Services</option>
                  <option *ngFor="let s of serviceCategories" [ngValue]="s.id">{{s.name}}</option>
                </select>
              </div>
              <div class="form-group"><label>Rebate % (of avg bill)</label><input type="number" [(ngModel)]="createForm.rebatePercent" step="0.1"></div>
              <div class="form-group"><label>Fixed Amount (R, optional)</label><input type="number" [(ngModel)]="createForm.fixedAmount" step="0.01" placeholder="Overrides % if set"></div>
            </div>
          </div>
          <div class="dialog-footer">
            <button class="btn-secondary" (click)="showCreateDialog = false">Cancel</button>
            <button class="btn-primary" (click)="createRebateType()" [disabled]="saving">{{saving ? 'Creating...' : 'Create Rebate Type'}}</button>
          </div>
        </div>
      </div>

      <!-- CALCULATE DIALOG -->
      <div class="dialog-overlay" *ngIf="showCalcDialog" (click)="showCalcDialog = false">
        <div class="dialog-panel" (click)="$event.stopPropagation()">
          <div class="dialog-header">
            <h2>Calculate Rebate Projections</h2>
            <button class="btn-icon" (click)="showCalcDialog = false"><mat-icon>close</mat-icon></button>
          </div>
          <div class="dialog-body">
            <p class="dialog-desc">Recalculation is idempotent — it updates existing Draft/Submitted projections and skips Approved ones (Guardrail E.19/20).</p>
            <div class="form-grid">
              <div class="form-group">
                <label>Financial Year</label>
                <select [(ngModel)]="calcForm.financialYearId">
                  <option *ngFor="let fy of financialYears" [ngValue]="fy.id">{{fy.yearCode}}</option>
                </select>
              </div>
              <div class="form-group"><label>Y2 Growth %</label><input type="number" [(ngModel)]="calcForm.growthRateY2" step="0.1"></div>
              <div class="form-group"><label>Y3 Growth %</label><input type="number" [(ngModel)]="calcForm.growthRateY3" step="0.1"></div>
            </div>
            <div class="warning-list" *ngIf="calcWarnings.length">
              <div class="warning-item" *ngFor="let w of calcWarnings"><mat-icon>warning</mat-icon><span>{{w}}</span></div>
            </div>
          </div>
          <div class="dialog-footer">
            <button class="btn-secondary" (click)="showCalcDialog = false">Close</button>
            <button class="btn-primary" (click)="calculateRebates()" [disabled]="calculating">{{calculating ? 'Calculating...' : 'Calculate'}}</button>
          </div>
        </div>
      </div>
    </div>
  `,
  styles: [`
    .page { padding: 24px; max-width: 1440px; margin: 0 auto; }
    .page-header { margin-bottom: 24px; display: flex; justify-content: space-between; align-items: flex-start; flex-wrap: wrap; gap: 12px; }
    .page-title { font-size: 28px; font-weight: 700; color: #1e293b; margin: 0 0 4px; }
    .page-subtitle { font-size: 14px; color: #94a3b8; margin: 0; }
    .header-actions { display: flex; gap: 10px; }
    .btn-primary { display: flex; align-items: center; gap: 6px; padding: 10px 20px; background: #0f2b46; color: white; border: none; border-radius: 8px; font-size: 13px; font-weight: 600; cursor: pointer; }
    .btn-primary:hover { background: #1a3a5c; }
    .btn-primary:disabled { opacity: 0.6; cursor: not-allowed; }
    .btn-primary mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .btn-secondary { display: flex; align-items: center; gap: 6px; padding: 10px 20px; background: white; color: #64748b; border: 1px solid #e2e8f0; border-radius: 8px; font-size: 13px; font-weight: 500; cursor: pointer; }
    .btn-secondary:hover { background: #f8fafc; }
    .btn-secondary:disabled { opacity: 0.5; cursor: not-allowed; }
    .btn-secondary mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .btn-sm { padding: 6px 14px; font-size: 12px; }
    .btn-icon { background: none; border: none; cursor: pointer; color: #64748b; padding: 4px; border-radius: 6px; display: flex; align-items: center; }
    .btn-icon:hover { background: #f1f5f9; color: #1e293b; }
    .btn-icon mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .btn-approve { color: #2e7d32; }
    .btn-approve:hover { background: #e8f5e9; }
    .btn-return { color: #e65100; }
    .btn-return:hover { background: #fff3e0; }

    .kpi-row { display: grid; grid-template-columns: repeat(4, 1fr); gap: 12px; margin-bottom: 24px; }
    @media (max-width: 900px) { .kpi-row { grid-template-columns: repeat(2, 1fr); } }
    .kpi-card { background: white; border: 1px solid #e8ecf1; border-radius: 12px; padding: 16px; display: flex; align-items: flex-start; gap: 12px; box-shadow: 0 1px 3px rgba(15,43,70,0.04); }
    .kpi-icon-wrap { width: 40px; height: 40px; border-radius: 10px; display: flex; align-items: center; justify-content: center; }
    .kpi-icon-wrap.icon-blue { background: #e3f2fd; color: #1565c0; }
    .kpi-icon-wrap.icon-green { background: #e8f5e9; color: #2e7d32; }
    .kpi-icon-wrap.icon-red { background: #ffebee; color: #c62828; }
    .kpi-icon-wrap.icon-amber { background: #fff8e1; color: #e65100; }
    .kpi-icon-wrap mat-icon { font-size: 22px; width: 22px; height: 22px; }
    .kpi-content { min-width: 0; }
    .kpi-label { font-size: 11px; color: #64748b; font-weight: 600; text-transform: uppercase; letter-spacing: 0.5px; }
    .kpi-value { font-size: 20px; font-weight: 700; color: #1e293b; font-family: 'SF Mono', ui-monospace, monospace; }
    .kpi-sub { font-size: 11px; color: #94a3b8; }

    .tab-bar { display: flex; gap: 4px; margin-bottom: 16px; padding: 4px; background: #f1f5f9; border-radius: 10px; width: fit-content; }
    .tab-btn { display: flex; align-items: center; gap: 6px; padding: 8px 16px; background: transparent; border: none; border-radius: 8px; font-size: 13px; font-weight: 500; color: #64748b; cursor: pointer; transition: all 0.15s; }
    .tab-btn mat-icon { font-size: 16px; width: 16px; height: 16px; }
    .tab-active { background: white; color: #0f2b46; font-weight: 600; box-shadow: 0 1px 4px rgba(15,43,70,0.12); }

    .card-container { background: white; border: 1px solid #e8ecf1; border-radius: 12px; box-shadow: 0 1px 3px rgba(15,43,70,0.04); margin-bottom: 16px; overflow: hidden; }
    .card-title-bar { display: flex; align-items: center; justify-content: space-between; padding: 16px 20px; border-bottom: 1px solid #e8ecf1; }
    .card-title-bar h2 { font-size: 15px; font-weight: 600; color: #1e293b; margin: 0; display: flex; align-items: center; gap: 8px; }
    .card-title-bar h2 mat-icon { font-size: 20px; width: 20px; height: 20px; color: #42a5f5; }
    .title-actions { display: flex; align-items: center; gap: 8px; }
    .card-body { padding: 20px; overflow-x: auto; }
    .record-count { font-size: 12px; color: #94a3b8; background: #f1f5f9; padding: 4px 10px; border-radius: 12px; }

    .grap-notice { display: flex; align-items: flex-start; gap: 8px; background: #e8f5e9; border: 1px solid #c8e6c9; border-radius: 8px; padding: 10px 14px; margin-bottom: 14px; font-size: 12px; color: #1b5e20; }
    .grap-notice mat-icon { font-size: 18px; width: 18px; height: 18px; color: #2e7d32; flex-shrink: 0; }

    .data-table { width: 100%; border-collapse: collapse; font-size: 13px; }
    .data-table th { padding: 10px 12px; text-align: left; font-weight: 600; color: #64748b; border-bottom: 2px solid #e8ecf1; font-size: 11px; text-transform: uppercase; letter-spacing: 0.5px; }
    .data-table td { padding: 10px 12px; border-bottom: 1px solid #f1f5f9; color: #1e293b; }
    .data-table tr:hover { background: #f8fafc; }
    .total-row { background: #f8fafc; border-top: 2px solid #e8ecf1; }
    .text-right { text-align: right !important; }
    .fw-600 { font-weight: 600; }
    .mono { font-family: 'SF Mono', ui-monospace, monospace; font-size: 12px; }
    .cat-badge { padding: 3px 8px; border-radius: 4px; font-size: 11px; font-weight: 600; }
    .cat-indigent { background: #fff3e0; color: #e65100; }
    .cat-seniorcitizen { background: #e3f2fd; color: #1565c0; }
    .cat-earlypayment { background: #e8f5e9; color: #2e7d32; }
    .cat-other { background: #f1f5f9; color: #64748b; }
    .status-badge { padding: 3px 10px; border-radius: 20px; font-size: 11px; font-weight: 600; }
    .status-draft { background: #f1f5f9; color: #64748b; }
    .status-submitted { background: #fff3e0; color: #e65100; }
    .status-underreview { background: #fff8e1; color: #e65100; }
    .status-approved { background: #e8f5e9; color: #1b5e20; }
    .status-rejected { background: #ffebee; color: #c62828; }
    .status-returnedforcorrection { background: #fce4ec; color: #ad1457; }
    .action-btns { display: flex; gap: 4px; }

    .audit-section { margin-top: 20px; padding: 16px; background: #f8fafc; border: 1px solid #e8ecf1; border-radius: 10px; }
    .audit-section h3 { font-size: 13px; font-weight: 600; color: #1e293b; margin: 0 0 12px; display: flex; align-items: center; gap: 6px; }
    .audit-section h3 mat-icon { font-size: 16px; width: 16px; height: 16px; color: #64748b; }
    .audit-loading, .audit-empty { font-size: 12px; color: #94a3b8; display: flex; align-items: center; gap: 6px; }
    .audit-loading mat-icon { font-size: 14px; width: 14px; height: 14px; }
    .audit-table { width: 100%; border-collapse: collapse; font-size: 12px; background: white; border-radius: 8px; overflow: hidden; }
    .audit-table th { padding: 7px 10px; text-align: left; font-weight: 600; color: #64748b; border-bottom: 2px solid #e8ecf1; font-size: 10px; text-transform: uppercase; letter-spacing: 0.5px; }
    .audit-table td { padding: 7px 10px; border-bottom: 1px solid #f1f5f9; color: #1e293b; }
    .audit-return td { background: #fff8f8; }
    .audit-ts { font-size: 11px; white-space: nowrap; }
    .audit-details { color: #475569; max-width: 420px; }
    .audit-action { padding: 2px 8px; border-radius: 4px; font-size: 10px; font-weight: 700; text-transform: uppercase; background: #f1f5f9; color: #475569; }
    .audit-returnedforcorrection { background: #fce4ec; color: #ad1457; }
    .audit-approved { background: #e8f5e9; color: #1b5e20; }
    .audit-submitted { background: #fff3e0; color: #e65100; }
    .empty-state { text-align: center; padding: 30px; color: #94a3b8; }
    .empty-state mat-icon { font-size: 32px; width: 32px; height: 32px; color: #cbd5e1; }
    .empty-state p { margin: 8px 0 0; font-size: 13px; }

    .dialog-overlay { position: fixed; top: 0; left: 0; right: 0; bottom: 0; background: rgba(0,0,0,0.5); z-index: 1000; display: flex; align-items: center; justify-content: center; }
    .dialog-panel { background: white; border-radius: 16px; width: 580px; max-width: 95vw; max-height: 90vh; overflow-y: auto; box-shadow: 0 20px 60px rgba(0,0,0,0.15); }
    .dialog-header { display: flex; justify-content: space-between; align-items: center; padding: 20px 24px; border-bottom: 1px solid #e8ecf1; }
    .dialog-header h2 { margin: 0; font-size: 18px; font-weight: 600; color: #1e293b; }
    .dialog-body { padding: 24px; }
    .dialog-desc { font-size: 13px; color: #64748b; line-height: 1.6; margin: 0 0 16px; }
    .dialog-footer { display: flex; justify-content: flex-end; gap: 10px; padding: 16px 24px; border-top: 1px solid #e8ecf1; }
    .form-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; }
    .form-group { display: flex; flex-direction: column; gap: 4px; }
    .form-group.full-width { grid-column: 1 / -1; }
    .form-group label { font-size: 12px; font-weight: 600; color: #64748b; text-transform: uppercase; letter-spacing: 0.5px; }
    .form-group input, .form-group select { padding: 8px 12px; border: 1px solid #e2e8f0; border-radius: 8px; font-size: 13px; color: #1e293b; outline: none; }
    .form-group input:focus, .form-group select:focus { border-color: #0f2b46; }

    .warning-list { margin-top: 16px; display: flex; flex-direction: column; gap: 6px; }
    .warning-item { display: flex; align-items: flex-start; gap: 8px; padding: 8px 12px; background: #fff8e1; border: 1px solid #ffe082; border-radius: 8px; font-size: 12px; color: #6d4c00; }
    .warning-item mat-icon { font-size: 16px; width: 16px; height: 16px; color: #f9a825; flex-shrink: 0; }
  `]
})
export class RebatesPage implements OnInit {
  rebateTypes: RebateType[] = [];
  rebateProjections: RebateProjection[] = [];
  indigentProjections: RebateProjection[] = [];
  otherProjections: RebateProjection[] = [];
  serviceCategories: ServiceCategory[] = [];
  financialYears: FinancialYear[] = [];
  kpiCards: any[] = [];
  indigentY1 = 0; indigentY2 = 0; indigentY3 = 0;
  otherY1 = 0; otherY2 = 0; otherY3 = 0;
  activeTab: 'indigent' | 'other' = 'indigent';
  showCreateDialog = false;
  showCalcDialog = false;
  saving = false;
  calculating = false;
  calcWarnings: string[] = [];
  createForm: any = { category: 'Indigent', rebatePercent: 100, serviceCategoryId: null };
  calcForm: any = { financialYearId: 0, growthRateY2: 5.5, growthRateY3: 5.5 };

  expandedRebateId: number | null = null;
  rebateAuditHistory: AuditTrailEntry[] = [];
  auditLoading = false;

  get hasIndigentSubmitted(): boolean { return this.indigentProjections.some(r => r.status === 'Submitted'); }
  get hasOtherSubmitted(): boolean { return this.otherProjections.some(r => r.status === 'Submitted'); }

  constructor(private api: ApiService, private cdr: ChangeDetectorRef) {}

  ngOnInit() {
    this.loadData();
    this.api.getServiceCategories().subscribe(d => { this.serviceCategories = d; this.cdr.markForCheck(); });
    this.api.getFinancialYears().subscribe(fys => { this.financialYears = fys; if (fys.length) this.calcForm.financialYearId = fys[0].id; this.cdr.markForCheck(); });
  }

  setTab(tab: 'indigent' | 'other') { this.activeTab = tab; this.expandedRebateId = null; this.rebateAuditHistory = []; this.cdr.markForCheck(); }

  toggleRebateExpand(id: number) {
    if (this.expandedRebateId === id) { this.expandedRebateId = null; this.rebateAuditHistory = []; this.cdr.markForCheck(); return; }
    this.expandedRebateId = id;
    this.rebateAuditHistory = [];
    this.auditLoading = true;
    this.cdr.markForCheck();
    this.api.getRebateProjectionAuditHistory(id).subscribe({
      next: (entries) => { this.rebateAuditHistory = entries; this.auditLoading = false; this.cdr.markForCheck(); },
      error: () => { this.auditLoading = false; this.cdr.markForCheck(); }
    });
  }

  loadData() {
    this.api.getRebateTypes().subscribe(data => { this.rebateTypes = data; this.buildKpis(); this.cdr.markForCheck(); });
    this.api.getRebateProjections().subscribe(data => {
      this.rebateProjections = data;
      this.indigentProjections = data.filter(r => r.rebateCategory === 'Indigent');
      this.otherProjections    = data.filter(r => r.rebateCategory !== 'Indigent');
      this.indigentY1 = this.indigentProjections.reduce((s, r) => s + r.year1Amount, 0);
      this.indigentY2 = this.indigentProjections.reduce((s, r) => s + r.year2Amount, 0);
      this.indigentY3 = this.indigentProjections.reduce((s, r) => s + r.year3Amount, 0);
      this.otherY1 = this.otherProjections.reduce((s, r) => s + r.year1Amount, 0);
      this.otherY2 = this.otherProjections.reduce((s, r) => s + r.year2Amount, 0);
      this.otherY3 = this.otherProjections.reduce((s, r) => s + r.year3Amount, 0);
      this.buildKpis();
      this.cdr.markForCheck();
    });
  }

  buildKpis() {
    const totalY1 = this.indigentY1 + this.otherY1;
    this.kpiCards = [
      { icon: 'discount', label: 'Rebate Types', value: this.rebateTypes.length.toString(), subtitle: 'Data-driven (D.16)', colorClass: 'icon-blue' },
      { icon: 'volunteer_activism', label: 'Indigent Total Y1', value: this.formatCurrency(this.indigentY1), subtitle: 'BILB23/30', colorClass: 'icon-amber' },
      { icon: 'category', label: 'Other Rebates Y1', value: this.formatCurrency(this.otherY1), subtitle: 'BILB24/32', colorClass: 'icon-green' },
      { icon: 'account_balance', label: 'Total Rebates Y1', value: this.formatCurrency(totalY1), subtitle: 'All categories', colorClass: 'icon-red' },
    ];
  }

  createRebateType() {
    this.saving = true;
    this.api.createRebateType(this.createForm).subscribe({
      next: () => { this.saving = false; this.showCreateDialog = false; this.createForm = { category: 'Indigent', rebatePercent: 100, serviceCategoryId: null }; this.loadData(); },
      error: () => { this.saving = false; this.cdr.markForCheck(); }
    });
  }

  calculateRebates() {
    this.calculating = true;
    this.calcWarnings = [];
    this.api.calculateRebateProjections(this.calcForm).subscribe({
      next: (result: any) => {
        this.calculating = false;
        this.calcWarnings = result.warnings || [];
        if (!this.calcWarnings.length) this.showCalcDialog = false;
        this.loadData();
        this.cdr.markForCheck();
      },
      error: () => { this.calculating = false; this.cdr.markForCheck(); }
    });
  }

  submitProjection(id: number) {
    this.api.submitRebateProjection(id).subscribe({ next: () => this.loadData(), error: (err: any) => alert(err?.error?.message || 'Submit failed') });
  }

  approveProjection(id: number) {
    this.api.approveRebateProjection(id).subscribe({ next: () => this.loadData(), error: (err: any) => alert(err?.error?.message || 'Approve failed') });
  }

  returnProjection(id: number) {
    this.api.returnRebateProjection(id).subscribe({ next: () => this.loadData() });
  }

  approveAllIndigent() {
    this.saving = true;
    const fy = this.calcForm.financialYearId;
    this.api.approveAllIndigentRebates(fy).subscribe({
      next: () => { this.saving = false; this.loadData(); this.cdr.markForCheck(); },
      error: () => { this.saving = false; this.cdr.markForCheck(); }
    });
  }

  approveAllOther() {
    this.saving = true;
    const fy = this.calcForm.financialYearId;
    this.api.approveAllOtherRebates(fy).subscribe({
      next: () => { this.saving = false; this.loadData(); this.cdr.markForCheck(); },
      error: () => { this.saving = false; this.cdr.markForCheck(); }
    });
  }

  statusClass(status: string): string {
    return 'status-' + status.toLowerCase().replace(/\s/g, '').replace('returnedfor', 'returnedfor');
  }

  formatCurrency(v: number): string {
    if (!v) return 'R 0';
    const abs = Math.abs(v); const sign = v < 0 ? '-' : '';
    if (abs >= 1e9) return sign + 'R ' + (abs / 1e9).toFixed(1) + 'B';
    if (abs >= 1e6) return sign + 'R ' + (abs / 1e6).toFixed(1) + 'M';
    if (abs >= 1e3) return sign + 'R ' + (abs / 1e3).toFixed(0) + 'K';
    return sign + 'R ' + abs.toFixed(0);
  }
}
