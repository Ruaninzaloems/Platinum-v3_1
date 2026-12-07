import { Component, OnInit, ChangeDetectorRef, ChangeDetectionStrategy } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { ApiService } from '../../../core/services/api.service';
import { DraftRevenueBudget, BillingIntegrationStatus, BudgetVersionSummary, FinancialYear } from '../../../core/models/budget.models';

// BILB4 (string approval gate), BILB16 (generate), BILB28/29 (mSCOA validation), BILB31 (view)
@Component({
  selector: 'app-draft-budget-page',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [CommonModule, FormsModule, RouterLink, MatIconModule, MatButtonModule],
  template: `
    <div class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title">Draft Revenue Budget</h1>
          <p class="page-subtitle">Consolidated revenue view, mSCOA validation and budget string approval gate (BILB4, BILB16, BILB28/29, BILB31)</p>
        </div>
        <div class="header-actions">
          <button class="btn-secondary" (click)="runValidation()">
            <mat-icon>verified</mat-icon> Validate mSCOA
          </button>
          <button class="btn-primary" (click)="showGenerateDialog = true">
            <mat-icon>code</mat-icon> Generate Budget Strings
          </button>
        </div>
      </div>

      <!-- Integration Status Bar -->
      <div class="integration-bar" *ngIf="integrationStatus">
        <div class="int-item">
          <mat-icon [ngClass]="statusIcon(integrationStatus.status)">
            {{integrationStatus.status === 'Integrated' ? 'check_circle' : integrationStatus.status === 'Ready' ? 'pending' : 'hourglass_empty'}}
          </mat-icon>
          <span>Status: <strong>{{integrationStatus.status}}</strong></span>
        </div>
        <div class="int-item">
          <span>Projections: <strong>{{integrationStatus.projectionsApproved}}</strong> approved, {{integrationStatus.projectionsPending}} pending</span>
        </div>
        <div class="int-item">
          <span>Rates: <strong>{{integrationStatus.propertyRatesApproved || 0}}</strong> approved, {{integrationStatus.propertyRatesPending || 0}} pending</span>
        </div>
        <div class="int-item">
          <span>Rebates: <strong>{{integrationStatus.rebatesApproved}}</strong> approved</span>
        </div>
        <div class="int-item">
          <span>Budget Strings: <strong>{{integrationStatus.budgetStringsGenerated}}</strong></span>
        </div>
        <div class="int-item" *ngIf="integrationStatus.batchesPendingApproval > 0">
          <mat-icon class="text-amber">pending_actions</mat-icon>
          <span class="text-amber"><strong>{{integrationStatus.batchesPendingApproval}}</strong> string batch(es) awaiting approval (BILB4)</span>
        </div>
        <div class="int-item" *ngIf="integrationStatus.hasValidationErrors">
          <mat-icon class="text-red">error</mat-icon>
          <span class="text-red">mSCOA validation errors present — review before submitting</span>
        </div>
      </div>

      <!-- mSCOA Validation Report (BILB28/29) -->
      <div class="card-container" *ngIf="validationReport" [ngClass]="validationReport.isValid ? 'card-success' : 'card-error'">
        <div class="card-title-bar">
          <h2>
            <mat-icon [ngClass]="validationReport.isValid ? 'text-green' : 'text-red'">{{validationReport.isValid ? 'check_circle' : 'error'}}</mat-icon>
            mSCOA Validation Report (BILB28/29)
          </h2>
          <div class="title-right">
            <span class="record-count">{{validationReport.isValid ? 'All segments valid' : (validationReport.segmentIssues.length + validationReport.monthlyTotalIssues.length + validationReport.mtrefIssues.length) + ' issues'}}</span>
            <button class="btn-icon" (click)="validationReport = null"><mat-icon>close</mat-icon></button>
          </div>
        </div>
        <div class="card-body" *ngIf="!validationReport.isValid">
          <div *ngIf="validationReport.segmentIssues.length">
            <p class="section-label">Missing mSCOA Segments</p>
            <div class="issue-item" *ngFor="let issue of validationReport.segmentIssues">
              <span class="entity-tag">{{issue.entityType}} #{{issue.entityId}}</span>
              <span class="issue-svc">{{issue.serviceName}}</span>
              <span class="status-badge status-draft">{{issue.status}}</span>
              <span class="missing-segs">Missing: {{issue.missingSegments.join(', ')}}</span>
              <span class="mono">{{formatCurrency(issue.year1Amount)}}</span>
            </div>
          </div>
          <div *ngIf="validationReport.monthlyTotalIssues.length">
            <p class="section-label">Monthly Total Issues (Guardrail C.13)</p>
            <div class="issue-item warn" *ngFor="let msg of validationReport.monthlyTotalIssues"><mat-icon>warning</mat-icon><span>{{msg}}</span></div>
          </div>
          <div *ngIf="validationReport.mtrefIssues.length">
            <p class="section-label">MTREF Completeness Issues (Guardrail C.12)</p>
            <div class="issue-item warn" *ngFor="let msg of validationReport.mtrefIssues"><mat-icon>warning</mat-icon><span>{{msg}}</span></div>
          </div>
        </div>
        <div class="card-body" *ngIf="validationReport.isValid">
          <p class="valid-msg"><mat-icon>check_circle</mat-icon> All {{validationReport.totalGrap9Projections}} GRAP 9 projections and {{validationReport.totalPropertyRatesProjections}} property rates projections have complete mSCOA segments. Monthly totals and MTREF are within tolerance.</p>
        </div>
      </div>

      <!-- KPI Cards -->
      <div class="kpi-row" *ngIf="draftBudget">
        <div class="kpi-card">
          <div class="kpi-icon-wrap icon-blue"><mat-icon>trending_up</mat-icon></div>
          <div class="kpi-content">
            <div class="kpi-label">Gross Revenue</div>
            <div class="kpi-value">{{formatCurrency(draftBudget.totalGrossRevenue)}}</div>
            <div class="kpi-sub">Before rebates</div>
          </div>
        </div>
        <div class="kpi-card">
          <div class="kpi-icon-wrap icon-red"><mat-icon>discount</mat-icon></div>
          <div class="kpi-content">
            <div class="kpi-label">Total Rebates</div>
            <div class="kpi-value">{{formatCurrency(draftBudget.totalRebates)}}</div>
            <div class="kpi-sub">Indigent + other</div>
          </div>
        </div>
        <div class="kpi-card">
          <div class="kpi-icon-wrap icon-green"><mat-icon>account_balance</mat-icon></div>
          <div class="kpi-content">
            <div class="kpi-label">Net Revenue</div>
            <div class="kpi-value">{{formatCurrency(draftBudget.totalNetRevenue)}}</div>
            <div class="kpi-sub">GRAP 9 + GRAP 23</div>
          </div>
        </div>
        <div class="kpi-card">
          <div class="kpi-icon-wrap icon-teal"><mat-icon>code</mat-icon></div>
          <div class="kpi-content">
            <div class="kpi-label">Budget Strings</div>
            <div class="kpi-value">{{draftBudget.budgetStringsGenerated}}</div>
            <div class="kpi-sub">mSCOA 7-segment strings</div>
          </div>
        </div>
      </div>

      <!-- GRAP 9: Service Charge Revenue -->
      <div class="card-container" *ngIf="draftBudget && grap9Lines.length">
        <div class="card-title-bar">
          <h2>
            <mat-icon>table_chart</mat-icon> GRAP 9 — Service Charge Revenue
            <span class="grap-badge grap-9">GRAP 9</span>
          </h2>
          <span class="record-count">{{grap9Lines.length}} services</span>
        </div>
        <div class="card-body">
          <table class="data-table">
            <thead>
              <tr>
                <th>Service</th>
                <th>mSCOA Item</th>
                <th>Fund</th>
                <th>Function</th>
                <th class="text-right">Gross</th>
                <th class="text-right">Rebates</th>
                <th class="text-right">Net</th>
                <th class="text-right">Y1</th>
                <th class="text-right">Y2</th>
                <th class="text-right">Y3</th>
              </tr>
            </thead>
            <tbody>
              <tr *ngFor="let line of grap9Lines">
                <td class="fw-600">{{line.serviceCategoryName}}</td>
                <td><span class="scoa-tag" *ngIf="line.scoaItemCode">{{line.scoaItemCode}}</span><span class="missing-tag" *ngIf="!line.scoaItemCode">!</span></td>
                <td><span class="scoa-tag" *ngIf="line.scoaFundCode">{{line.scoaFundCode}}</span></td>
                <td><span class="scoa-tag" *ngIf="line.scoaFunctionCode">{{line.scoaFunctionCode}}</span></td>
                <td class="text-right mono">{{formatCurrency(line.grossRevenue)}}</td>
                <td class="text-right mono text-red">-{{formatCurrency(line.rebates)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(line.netRevenue)}}</td>
                <td class="text-right mono">{{formatCurrency(line.year1Amount)}}</td>
                <td class="text-right mono">{{formatCurrency(line.year2Amount)}}</td>
                <td class="text-right mono">{{formatCurrency(line.year3Amount)}}</td>
              </tr>
              <tr class="total-row" *ngIf="grap9Lines.length > 1">
                <td class="fw-600" colspan="4">GRAP 9 SUBTOTAL</td>
                <td class="text-right mono fw-600">{{formatCurrency(grap9Gross)}}</td>
                <td class="text-right mono text-red fw-600">-{{formatCurrency(grap9Rebates)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(grap9Net)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(grap9Y1)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(grap9Y2)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(grap9Y3)}}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>

      <!-- GRAP 23: Property Rates Revenue -->
      <div class="card-container grap23-card" *ngIf="draftBudget && grap23Lines.length">
        <div class="card-title-bar">
          <h2>
            <mat-icon>home_work</mat-icon> GRAP 23 — Property Rates Revenue (MPRA)
            <span class="grap-badge grap-23">GRAP 23</span>
          </h2>
          <div class="title-right">
            <span class="record-count">{{grap23Lines.length}} categories</span>
            <a class="btn-link" routerLink="/billing/property-rates"><mat-icon>open_in_new</mat-icon> Manage Rates</a>
          </div>
        </div>
        <div class="card-body">
          <div class="grap23-notice">
            <mat-icon>info</mat-icon>
            <span>Property rates are recognised under <strong>GRAP 23</strong> (valuation-roll based, MPRA). These are projected separately from GRAP 9 service charges and require distinct mSCOA classification.</span>
          </div>
          <table class="data-table">
            <thead>
              <tr>
                <th>Property Category</th>
                <th>mSCOA Item</th>
                <th>Fund</th>
                <th>Function</th>
                <th class="text-right">Gross</th>
                <th class="text-right">Deductions</th>
                <th class="text-right">Net (Y1)</th>
                <th class="text-right">Y2</th>
                <th class="text-right">Y3</th>
              </tr>
            </thead>
            <tbody>
              <tr *ngFor="let line of grap23Lines">
                <td class="fw-600">
                  <span class="cat-badge">{{line.serviceCategoryName}}</span>
                </td>
                <td><span class="scoa-tag" *ngIf="line.scoaItemCode">{{line.scoaItemCode}}</span><span class="missing-tag" *ngIf="!line.scoaItemCode">!</span></td>
                <td><span class="scoa-tag" *ngIf="line.scoaFundCode">{{line.scoaFundCode}}</span></td>
                <td><span class="scoa-tag" *ngIf="line.scoaFunctionCode">{{line.scoaFunctionCode}}</span></td>
                <td class="text-right mono">{{formatCurrency(line.grossRevenue)}}</td>
                <td class="text-right mono text-red">-{{formatCurrency(line.rebates)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(line.netRevenue)}}</td>
                <td class="text-right mono">{{formatCurrency(line.year2Amount)}}</td>
                <td class="text-right mono">{{formatCurrency(line.year3Amount)}}</td>
              </tr>
              <tr class="total-row" *ngIf="grap23Lines.length > 1">
                <td class="fw-600" colspan="4">GRAP 23 SUBTOTAL</td>
                <td class="text-right mono fw-600">{{formatCurrency(grap23Gross)}}</td>
                <td class="text-right mono text-red fw-600">-{{formatCurrency(grap23Rebates)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(grap23Net)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(grap23Y2)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(grap23Y3)}}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>

      <!-- No GRAP 23 data hint -->
      <div class="grap23-empty" *ngIf="draftBudget && !grap23Lines.length">
        <mat-icon>home_work</mat-icon>
        <span>No GRAP 23 property rates projections yet.</span>
        <a class="btn-link" routerLink="/billing/property-rates"><mat-icon>add</mat-icon> Add Property Rates</a>
      </div>

      <!-- Combined totals row -->
      <div class="combined-total" *ngIf="draftBudget && (grap9Lines.length || grap23Lines.length)">
        <div class="total-item">
          <div class="total-label">GRAP 9 Net Revenue</div>
          <div class="total-value">{{formatCurrency(grap9Net)}}</div>
        </div>
        <div class="total-plus">+</div>
        <div class="total-item">
          <div class="total-label">GRAP 23 Net Revenue</div>
          <div class="total-value">{{formatCurrency(grap23Net)}}</div>
        </div>
        <div class="total-plus">=</div>
        <div class="total-item highlight">
          <div class="total-label">Total Net Revenue (Y1)</div>
          <div class="total-value">{{formatCurrency(draftBudget.totalNetRevenue)}}</div>
        </div>
      </div>

      <!-- Budget String Batches (BILB4 approval gate) -->
      <div class="card-container" *ngIf="stringBatches.length">
        <div class="card-title-bar">
          <h2><mat-icon>approval</mat-icon> Budget String Batches — Approval Gate (BILB4)</h2>
          <span class="record-count">{{stringBatches.length}} batches</span>
        </div>
        <div class="card-body">
          <div class="bilb4-notice">
            <mat-icon>info</mat-icon>
            <span>Generated budget strings must be <strong>Submitted</strong> and then <strong>Approved</strong> before they are treated as final for integration into the consolidated budget (BILB4).</span>
          </div>
          <table class="data-table">
            <thead>
              <tr>
                <th>Generated</th>
                <th>By</th>
                <th class="text-right">Created</th>
                <th class="text-right">Updated</th>
                <th>Status</th>
                <th>Approved By</th>
                <th>Actions</th>
              </tr>
            </thead>
            <tbody>
              <tr *ngFor="let b of stringBatches">
                <td>{{b.generatedOn | date:'dd MMM yyyy HH:mm'}}</td>
                <td>{{b.generatedBy}}</td>
                <td class="text-right mono">{{b.stringsGenerated}}</td>
                <td class="text-right mono">{{b.stringsUpdated}}</td>
                <td><span class="status-badge" [ngClass]="statusClass(b.status)">{{b.status}}</span></td>
                <td>{{b.approvedBy || '-'}}</td>
                <td>
                  <div class="action-btns">
                    <button class="btn-icon" *ngIf="b.status === 'Draft'" (click)="submitBatch(b.id)" title="Submit for Approval"><mat-icon>send</mat-icon></button>
                    <button class="btn-icon btn-approve" *ngIf="b.status === 'Submitted'" (click)="approveBatch(b.id)" title="Approve (BILB4)"><mat-icon>check_circle</mat-icon></button>
                    <button class="btn-icon btn-return" *ngIf="b.status === 'Submitted'" (click)="rejectBatch(b.id)" title="Reject"><mat-icon>cancel</mat-icon></button>
                  </div>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>

      <!-- Generated Strings -->
      <div class="card-container" *ngIf="billingStrings.length">
        <div class="card-title-bar">
          <h2><mat-icon>code</mat-icon> Generated mSCOA Budget Strings</h2>
          <span class="record-count">{{billingStrings.length}} strings</span>
        </div>
        <div class="card-body">
          <table class="data-table">
            <thead>
              <tr>
                <th>Item Code</th>
                <th>Description</th>
                <th>Fund</th>
                <th>Function</th>
                <th>Region</th>
                <th class="text-right">Year 1</th>
                <th class="text-right">Year 2</th>
                <th class="text-right">Year 3</th>
              </tr>
            </thead>
            <tbody>
              <tr *ngFor="let s of billingStrings">
                <td class="mono fw-600">{{s.scoaItemCode}}</td>
                <td>{{s.description}}</td>
                <td class="mono">{{s.scoaFundCode}}</td>
                <td class="mono">{{s.scoaFunctionCode}}</td>
                <td class="mono">{{s.scoaRegionCode}}</td>
                <td class="text-right mono">{{formatCurrency(s.year1Amount)}}</td>
                <td class="text-right mono">{{formatCurrency(s.year2Amount)}}</td>
                <td class="text-right mono">{{formatCurrency(s.year3Amount)}}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>

      <div class="empty-page" *ngIf="!draftBudget">
        <mat-icon>summarize</mat-icon>
        <h2>No Revenue Projections Available</h2>
        <p>Calculate revenue projections and rebates first, then generate the draft revenue budget.</p>
      </div>

      <!-- GENERATE DIALOG -->
      <div class="dialog-overlay" *ngIf="showGenerateDialog" (click)="showGenerateDialog = false">
        <div class="dialog-panel" (click)="$event.stopPropagation()">
          <div class="dialog-header">
            <h2>Generate mSCOA Budget Strings</h2>
            <button class="btn-icon" (click)="showGenerateDialog = false"><mat-icon>close</mat-icon></button>
          </div>
          <div class="dialog-body">
            <p class="dialog-desc">Generates mSCOA 7-segment budget strings from <strong>Approved</strong> revenue projections. A batch approval record (Draft) will be created — you must Submit and Approve the batch before strings are treated as final (BILB4).</p>
            <div class="form-grid">
              <div class="form-group">
                <label>Budget Version</label>
                <select [(ngModel)]="generateForm.budgetVersionId">
                  <option *ngFor="let v of budgetVersions" [ngValue]="v.id">{{v.versionName}} ({{v.status}})</option>
                </select>
              </div>
              <div class="form-group">
                <label>Financial Year</label>
                <select [(ngModel)]="generateForm.financialYearId">
                  <option *ngFor="let fy of financialYears" [ngValue]="fy.id">{{fy.yearCode}}</option>
                </select>
              </div>
            </div>
            <div class="gen-result" *ngIf="generateResult">
              <mat-icon class="text-green">check_circle</mat-icon>
              <div>
                <p><strong>{{generateResult.stringsGenerated}}</strong> strings generated, <strong>{{generateResult.stringsUpdated}}</strong> updated</p>
                <p class="gen-note">A string batch record has been created in <strong>Draft</strong> status. Submit and Approve it below to complete BILB4.</p>
                <div class="warning-list" *ngIf="generateResult.warnings?.length">
                  <p class="warn-header"><mat-icon>warning</mat-icon> {{generateResult.warnings.length}} warning(s):</p>
                  <p *ngFor="let w of generateResult.warnings" class="warning-text">{{w}}</p>
                </div>
              </div>
            </div>
          </div>
          <div class="dialog-footer">
            <button class="btn-secondary" (click)="showGenerateDialog = false">Close</button>
            <button class="btn-primary" (click)="generateStrings()" [disabled]="generating">{{generating ? 'Generating...' : 'Generate Strings'}}</button>
          </div>
        </div>
      </div>
    </div>
  `,
  styles: [`
    .page { padding: 24px; max-width: 1440px; margin: 0 auto; }
    .page-header { margin-bottom: 16px; display: flex; justify-content: space-between; align-items: flex-start; flex-wrap: wrap; gap: 12px; }
    .page-title { font-size: 28px; font-weight: 700; color: #1e293b; margin: 0 0 4px; }
    .page-subtitle { font-size: 14px; color: #94a3b8; margin: 0; }
    .header-actions { display: flex; gap: 10px; }
    .btn-primary { display: flex; align-items: center; gap: 6px; padding: 10px 20px; background: #0f2b46; color: white; border: none; border-radius: 8px; font-size: 13px; font-weight: 600; cursor: pointer; }
    .btn-primary:hover { background: #1a3a5c; }
    .btn-primary:disabled { opacity: 0.6; cursor: not-allowed; }
    .btn-primary mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .btn-secondary { display: flex; align-items: center; gap: 6px; padding: 10px 20px; background: white; color: #64748b; border: 1px solid #e2e8f0; border-radius: 8px; font-size: 13px; cursor: pointer; }
    .btn-secondary:hover { background: #f8fafc; }
    .btn-secondary mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .btn-icon { background: none; border: none; cursor: pointer; color: #64748b; padding: 4px; border-radius: 6px; display: flex; align-items: center; }
    .btn-icon:hover { background: #f1f5f9; }
    .btn-icon mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .btn-approve { color: #2e7d32; } .btn-approve:hover { background: #e8f5e9; }
    .btn-return  { color: #c62828; } .btn-return:hover  { background: #ffebee; }

    .integration-bar { display: flex; gap: 16px; padding: 12px 20px; background: white; border: 1px solid #e8ecf1; border-radius: 10px; margin-bottom: 16px; flex-wrap: wrap; align-items: center; }
    .int-item { display: flex; align-items: center; gap: 6px; font-size: 13px; color: #475569; }
    .int-item mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .text-green { color: #2e7d32; } .text-amber { color: #e65100; } .text-red { color: #c62828; }

    .card-container { background: white; border: 1px solid #e8ecf1; border-radius: 12px; box-shadow: 0 1px 3px rgba(15,43,70,0.04); margin-bottom: 16px; overflow: hidden; }
    .card-success { border-color: #c8e6c9; }
    .card-error   { border-color: #ef9a9a; }
    .card-title-bar { display: flex; align-items: center; justify-content: space-between; padding: 16px 20px; border-bottom: 1px solid #e8ecf1; }
    .card-title-bar h2 { font-size: 15px; font-weight: 600; color: #1e293b; margin: 0; display: flex; align-items: center; gap: 8px; }
    .card-title-bar h2 mat-icon { font-size: 20px; width: 20px; height: 20px; color: #42a5f5; }
    .title-right { display: flex; align-items: center; gap: 8px; }
    .card-body { padding: 20px; overflow-x: auto; }
    .record-count { font-size: 12px; color: #94a3b8; background: #f1f5f9; padding: 4px 10px; border-radius: 12px; }

    .kpi-row { display: grid; grid-template-columns: repeat(4, 1fr); gap: 12px; margin-bottom: 24px; }
    @media (max-width: 900px) { .kpi-row { grid-template-columns: repeat(2, 1fr); } }
    .kpi-card { background: white; border: 1px solid #e8ecf1; border-radius: 12px; padding: 16px; display: flex; align-items: flex-start; gap: 12px; box-shadow: 0 1px 3px rgba(15,43,70,0.04); }
    .kpi-icon-wrap { width: 40px; height: 40px; border-radius: 10px; display: flex; align-items: center; justify-content: center; }
    .kpi-icon-wrap.icon-blue { background: #e3f2fd; color: #1565c0; }
    .kpi-icon-wrap.icon-green { background: #e8f5e9; color: #2e7d32; }
    .kpi-icon-wrap.icon-red { background: #ffebee; color: #c62828; }
    .kpi-icon-wrap.icon-teal { background: #e0f2f1; color: #00695c; }
    .kpi-icon-wrap mat-icon { font-size: 22px; width: 22px; height: 22px; }
    .kpi-content { min-width: 0; }
    .kpi-label { font-size: 11px; color: #64748b; font-weight: 600; text-transform: uppercase; letter-spacing: 0.5px; }
    .kpi-value { font-size: 20px; font-weight: 700; color: #1e293b; font-family: 'SF Mono', ui-monospace, monospace; }
    .kpi-sub { font-size: 11px; color: #94a3b8; }

    .data-table { width: 100%; border-collapse: collapse; font-size: 13px; }
    .data-table th { padding: 10px 12px; text-align: left; font-weight: 600; color: #64748b; border-bottom: 2px solid #e8ecf1; font-size: 11px; text-transform: uppercase; letter-spacing: 0.5px; white-space: nowrap; }
    .data-table td { padding: 10px 12px; border-bottom: 1px solid #f1f5f9; color: #1e293b; }
    .data-table tr:hover { background: #f8fafc; }
    .total-row { background: #f8fafc; border-top: 2px solid #e8ecf1; }
    .text-right { text-align: right !important; }
    .fw-600 { font-weight: 600; }
    .mono { font-family: 'SF Mono', ui-monospace, monospace; font-size: 12px; }

    .svc-badge { padding: 2px 8px; border-radius: 4px; font-size: 10px; font-weight: 700; text-transform: uppercase; }
    .grap-9  { background: #e3f2fd; color: #1565c0; }
    .grap-23 { background: #f3e5f5; color: #6a1b9a; }
    .scoa-tag { background: #e3f2fd; color: #1565c0; padding: 2px 6px; border-radius: 4px; font-size: 10px; font-weight: 600; font-family: monospace; }
    .missing-tag { background: #ffebee; color: #c62828; padding: 2px 6px; border-radius: 4px; font-size: 11px; font-weight: 700; }

    .status-badge { padding: 3px 10px; border-radius: 20px; font-size: 11px; font-weight: 600; }
    .status-draft { background: #f1f5f9; color: #64748b; }
    .status-submitted { background: #fff3e0; color: #e65100; }
    .status-approved { background: #e8f5e9; color: #1b5e20; }
    .status-rejected { background: #ffebee; color: #c62828; }
    .action-btns { display: flex; gap: 4px; }

    /* Validation report */
    .section-label { font-size: 12px; font-weight: 700; color: #64748b; text-transform: uppercase; letter-spacing: 0.5px; margin: 16px 0 8px; }
    .issue-item { display: flex; align-items: center; gap: 8px; padding: 8px 12px; background: #fff5f5; border: 1px solid #fed7d7; border-radius: 8px; margin-bottom: 6px; font-size: 12px; }
    .issue-item.warn { background: #fffbeb; border-color: #fde68a; }
    .issue-item.warn mat-icon { font-size: 16px; width: 16px; height: 16px; color: #d97706; }
    .entity-tag { background: #e2e8f0; color: #475569; padding: 2px 6px; border-radius: 4px; font-size: 11px; font-weight: 600; }
    .issue-svc { font-weight: 600; color: #1e293b; }
    .missing-segs { color: #c62828; font-weight: 600; font-size: 11px; }
    .valid-msg { display: flex; align-items: center; gap: 8px; color: #1b5e20; font-size: 13px; }
    .valid-msg mat-icon { font-size: 20px; width: 20px; height: 20px; }

    /* BILB4 notice */
    .bilb4-notice { display: flex; align-items: flex-start; gap: 8px; background: #fff8e1; border: 1px solid #ffe082; border-radius: 8px; padding: 10px 14px; margin-bottom: 14px; font-size: 12px; color: #6d4c00; }
    .bilb4-notice mat-icon { font-size: 18px; width: 18px; height: 18px; color: #f9a825; flex-shrink: 0; }

    .empty-page { text-align: center; padding: 80px 24px; color: #94a3b8; }
    .empty-page mat-icon { font-size: 48px; width: 48px; height: 48px; color: #cbd5e1; }
    .empty-page h2 { font-size: 18px; color: #64748b; margin: 12px 0 8px; }
    .empty-page p { font-size: 14px; margin: 0; }

    .dialog-overlay { position: fixed; top: 0; left: 0; right: 0; bottom: 0; background: rgba(0,0,0,0.5); z-index: 1000; display: flex; align-items: center; justify-content: center; }
    .dialog-panel { background: white; border-radius: 16px; width: 580px; max-width: 95vw; max-height: 90vh; overflow-y: auto; box-shadow: 0 20px 60px rgba(0,0,0,0.15); }
    .dialog-header { display: flex; justify-content: space-between; align-items: center; padding: 20px 24px; border-bottom: 1px solid #e8ecf1; }
    .dialog-header h2 { margin: 0; font-size: 18px; font-weight: 600; color: #1e293b; }
    .dialog-body { padding: 24px; }
    .dialog-desc { font-size: 13px; color: #64748b; line-height: 1.6; margin: 0 0 16px; }
    .dialog-footer { display: flex; justify-content: flex-end; gap: 10px; padding: 16px 24px; border-top: 1px solid #e8ecf1; }
    .form-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; }
    .form-group { display: flex; flex-direction: column; gap: 4px; }
    .form-group label { font-size: 12px; font-weight: 600; color: #64748b; text-transform: uppercase; letter-spacing: 0.5px; }
    .form-group input, .form-group select { padding: 8px 12px; border: 1px solid #e2e8f0; border-radius: 8px; font-size: 13px; color: #1e293b; outline: none; }
    .gen-result { display: flex; gap: 12px; margin-top: 16px; padding: 14px; background: #e8f5e9; border: 1px solid #c8e6c9; border-radius: 10px; }
    .gen-result p { margin: 0 0 4px; font-size: 13px; color: #1e293b; }
    .gen-note { font-size: 12px; color: #64748b !important; }
    .warn-header { display: flex; align-items: center; gap: 6px; color: #e65100 !important; font-weight: 600; }
    .warn-header mat-icon { font-size: 16px; width: 16px; height: 16px; }
    .warning-text { color: #e65100 !important; font-size: 12px !important; padding-left: 22px; }
    .warning-list { margin-top: 8px; }

    /* GRAP section badges */
    .grap-badge { padding: 2px 8px; border-radius: 4px; font-size: 10px; font-weight: 700; text-transform: uppercase; letter-spacing: 0.5px; margin-left: 8px; }
    .grap-9  { background: #e3f2fd; color: #1565c0; }
    .grap-23 { background: #f3e5f5; color: #6a1b9a; }
    .grap23-card { border-color: #ce93d8 !important; }
    .grap23-card .card-title-bar { background: #fdf4ff; }
    .grap23-card .card-title-bar h2 mat-icon { color: #ab47bc; }
    .grap23-notice { display: flex; align-items: flex-start; gap: 8px; background: #f3e5f5; border: 1px solid #ce93d8; border-radius: 8px; padding: 10px 14px; margin-bottom: 14px; font-size: 12px; color: #4a148c; line-height: 1.6; }
    .grap23-notice mat-icon { font-size: 16px; width: 16px; height: 16px; color: #ab47bc; flex-shrink: 0; margin-top: 1px; }
    .cat-badge { font-size: 12px; font-weight: 600; color: #4a148c; }
    .title-right { display: flex; align-items: center; gap: 10px; }
    .btn-link { display: flex; align-items: center; gap: 4px; font-size: 12px; font-weight: 600; color: #6a1b9a; text-decoration: none; padding: 4px 10px; border: 1px solid #ce93d8; border-radius: 6px; background: white; cursor: pointer; }
    .btn-link:hover { background: #f3e5f5; }
    .btn-link mat-icon { font-size: 14px; width: 14px; height: 14px; }

    /* GRAP 23 empty hint */
    .grap23-empty { display: flex; align-items: center; gap: 10px; background: #fdf4ff; border: 1px dashed #ce93d8; border-radius: 10px; padding: 14px 18px; margin-bottom: 16px; font-size: 13px; color: #7b1fa2; }
    .grap23-empty mat-icon { font-size: 20px; width: 20px; height: 20px; color: #ab47bc; }

    /* Combined total bar */
    .combined-total { display: flex; align-items: center; gap: 12px; background: white; border: 2px solid #0f2b46; border-radius: 12px; padding: 16px 24px; margin-bottom: 16px; flex-wrap: wrap; }
    .total-item { text-align: center; }
    .total-item.highlight { background: #0f2b46; color: white; border-radius: 8px; padding: 10px 20px; }
    .total-label { font-size: 10px; font-weight: 700; text-transform: uppercase; letter-spacing: 0.5px; color: #64748b; margin-bottom: 4px; }
    .total-item.highlight .total-label { color: #94a3b8; }
    .total-value { font-size: 18px; font-weight: 700; font-family: 'SF Mono', ui-monospace, monospace; color: #1e293b; }
    .total-item.highlight .total-value { color: white; font-size: 20px; }
    .total-plus { font-size: 24px; font-weight: 700; color: #94a3b8; }
  `]
})
export class DraftBudgetPage implements OnInit {
  draftBudget: DraftRevenueBudget | null = null;
  integrationStatus: any = null;
  billingStrings: any[] = [];
  stringBatches: any[] = [];
  budgetVersions: BudgetVersionSummary[] = [];
  financialYears: FinancialYear[] = [];
  validationReport: any = null;
  showGenerateDialog = false;
  generating = false;
  generateResult: any = null;
  generateForm: any = { budgetVersionId: 1, financialYearId: 0 };

  constructor(private api: ApiService, private cdr: ChangeDetectorRef) {}

  ngOnInit() { this.loadData(); }

  loadData() {
    this.api.getDraftRevenueBudget().subscribe(data => { this.draftBudget = data; this.cdr.markForCheck(); });
    this.api.getBillingIntegrationStatus().subscribe(data => { this.integrationStatus = data; this.cdr.markForCheck(); });
    this.api.getBillingBudgetStrings().subscribe(data => { this.billingStrings = data; this.cdr.markForCheck(); });
    this.api.getBudgetVersions().subscribe(data => { this.budgetVersions = data; if (data.length) this.generateForm.budgetVersionId = data[0].id; this.cdr.markForCheck(); });
    this.api.getFinancialYears().subscribe(fys => { this.financialYears = fys; if (fys.length) this.generateForm.financialYearId = fys[0].id; this.cdr.markForCheck(); });
    this.loadBatches();
  }

  loadBatches() {
    this.api.getBudgetStringBatches(undefined, this.generateForm.financialYearId).subscribe(data => {
      this.stringBatches = data || [];
      this.cdr.markForCheck();
    });
  }

  runValidation() {
    const fy = this.generateForm.financialYearId || 0;
    this.api.validateMscoaSegments(fy).subscribe(data => {
      this.validationReport = data;
      this.cdr.markForCheck();
    });
  }

  generateStrings() {
    this.generating = true;
    this.generateResult = null;
    this.api.generateBillingBudgetStrings(this.generateForm).subscribe({
      next: (result) => { this.generating = false; this.generateResult = result; this.loadData(); },
      error: () => { this.generating = false; this.cdr.markForCheck(); }
    });
  }

  submitBatch(id: number) {
    this.api.submitBudgetStringBatch(id).subscribe({ next: () => this.loadBatches() });
  }

  approveBatch(id: number) {
    this.api.approveBudgetStringBatch(id).subscribe({ next: () => { this.loadBatches(); this.loadData(); } });
  }

  rejectBatch(id: number) {
    this.api.rejectBudgetStringBatch(id, 'Rejected via UI').subscribe({ next: () => this.loadBatches() });
  }

  statusIcon(status: string): string {
    return status === 'Integrated' ? 'text-green' : status === 'Ready' ? 'text-amber' : 'text-red';
  }

  statusClass(status: string): string {
    const map: Record<string, string> = { Draft: 'status-draft', Submitted: 'status-submitted', Approved: 'status-approved', Rejected: 'status-rejected' };
    return map[status] || 'status-draft';
  }

  grapClass(serviceType: string): string {
    return serviceType === 'PropertyRates' ? 'grap-23' : 'grap-9';
  }

  get grap9Lines(): any[] {
    return this.draftBudget?.lines?.filter((l: any) => l.serviceType !== 'PropertyRates') ?? [];
  }

  get grap23Lines(): any[] {
    return this.draftBudget?.lines?.filter((l: any) => l.serviceType === 'PropertyRates') ?? [];
  }

  private sumLines(lines: any[], field: string): number {
    return lines.reduce((a: number, l: any) => a + (l[field] || 0), 0);
  }

  get grap9Gross()   { return this.sumLines(this.grap9Lines, 'grossRevenue'); }
  get grap9Rebates() { return this.sumLines(this.grap9Lines, 'rebates'); }
  get grap9Net()     { return this.sumLines(this.grap9Lines, 'netRevenue'); }
  get grap9Y1()      { return this.sumLines(this.grap9Lines, 'year1Amount'); }
  get grap9Y2()      { return this.sumLines(this.grap9Lines, 'year2Amount'); }
  get grap9Y3()      { return this.sumLines(this.grap9Lines, 'year3Amount'); }

  get grap23Gross()   { return this.sumLines(this.grap23Lines, 'grossRevenue'); }
  get grap23Rebates() { return this.sumLines(this.grap23Lines, 'rebates'); }
  get grap23Net()     { return this.sumLines(this.grap23Lines, 'netRevenue'); }
  get grap23Y2()      { return this.sumLines(this.grap23Lines, 'year2Amount'); }
  get grap23Y3()      { return this.sumLines(this.grap23Lines, 'year3Amount'); }

  formatCurrency(v: number): string {
    if (!v) return 'R 0';
    const abs = Math.abs(v); const sign = v < 0 ? '-' : '';
    if (abs >= 1e9) return sign + 'R ' + (abs / 1e9).toFixed(1) + 'B';
    if (abs >= 1e6) return sign + 'R ' + (abs / 1e6).toFixed(1) + 'M';
    if (abs >= 1e3) return sign + 'R ' + (abs / 1e3).toFixed(0) + 'K';
    return sign + 'R ' + abs.toFixed(0);
  }
}
