import { Component, OnInit, ChangeDetectorRef, ChangeDetectionStrategy } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatAutocompleteModule, MatAutocompleteSelectedEvent } from '@angular/material/autocomplete';
import { MatInputModule } from '@angular/material/input';
import { ApiService } from '../../../core/services/api.service';
import { ConstantsApiService } from '../../../core/services/constants-api.service';
import { FinancialYear, ServiceCategory, ScoaSegment } from '../../../core/models/budget.models';
import { Subject, catchError, distinctUntilChanged, forkJoin, of, switchMap, timer } from 'rxjs';

const PROPERTY_CATEGORIES = [
  { value: 'Residential',  label: 'Residential' },
  { value: 'Commercial',   label: 'Commercial' },
  { value: 'Industrial',   label: 'Industrial' },
  { value: 'Agricultural', label: 'Agricultural' },
  { value: 'NGO',          label: 'NGO (Non-Profit)' },
  { value: 'Government',   label: 'Government' },
];

type ScoaSearchType = 'item' | 'fund' | 'function' | 'region' | 'costing' | 'project';

@Component({
  selector: 'app-property-rates-page',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [CommonModule, FormsModule, MatIconModule, MatButtonModule, MatAutocompleteModule, MatInputModule],
  template: `
    <div class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title">Property Rates — GRAP 23</h1>
          <p class="page-subtitle">Valuation-roll based revenue projections per property category (BILB2 / MPRA)</p>
        </div>
        <div class="header-actions">
          <button class="btn-secondary" (click)="submitAll()" [disabled]="!draftProjections.length">
            <mat-icon>send</mat-icon> Submit All
          </button>
          <button class="btn-secondary" (click)="approveAll()" [disabled]="!submittedProjections.length">
            <mat-icon>check_circle</mat-icon> Approve All
          </button>
          <button class="btn-secondary" (click)="openImportDialog()">
            <mat-icon>upload_file</mat-icon> Import from CSV/Excel
          </button>
          <button class="btn-primary" (click)="openEntryDialog()">
            <mat-icon>add</mat-icon> New Projection
          </button>
        </div>
      </div>

      <!-- KPI summary row -->
      <div class="kpi-row" *ngIf="projections.length">
        <div class="kpi-card">
          <div class="kpi-icon-wrap icon-purple"><mat-icon>home_work</mat-icon></div>
          <div class="kpi-content">
            <div class="kpi-label">Total Properties</div>
            <div class="kpi-value">{{totalProperties | number}}</div>
            <div class="kpi-sub">Across all categories</div>
          </div>
        </div>
        <div class="kpi-card">
          <div class="kpi-icon-wrap icon-blue"><mat-icon>trending_up</mat-icon></div>
          <div class="kpi-content">
            <div class="kpi-label">Gross Revenue</div>
            <div class="kpi-value">{{formatCurrency(totalGross)}}</div>
            <div class="kpi-sub">Before exemptions &amp; rebates</div>
          </div>
        </div>
        <div class="kpi-card">
          <div class="kpi-icon-wrap icon-green"><mat-icon>account_balance</mat-icon></div>
          <div class="kpi-content">
            <div class="kpi-label">Net Revenue (Y1)</div>
            <div class="kpi-value">{{formatCurrency(totalNet)}}</div>
            <div class="kpi-sub">After deductions</div>
          </div>
        </div>
        <div class="kpi-card">
          <div class="kpi-icon-wrap icon-teal"><mat-icon>calendar_today</mat-icon></div>
          <div class="kpi-content">
            <div class="kpi-label">MTREF Y3</div>
            <div class="kpi-value">{{formatCurrency(totalY3)}}</div>
            <div class="kpi-sub">3-year projection</div>
          </div>
        </div>
      </div>

      <!-- mSCOA incomplete warning banner (shown after Submit All skips records) -->
      <div class="mscooa-warning-banner" *ngIf="skippedProjections.length">
        <mat-icon>warning</mat-icon>
        <div>
          <strong>{{skippedProjections.length}} projection{{skippedProjections.length > 1 ? 's' : ''}} skipped — incomplete mSCOA segments:</strong>
          <ul class="skip-list">
            <li *ngFor="let s of skippedProjections">
              <strong>{{s.label}}</strong> — missing: {{s.missing.join(', ')}}
            </li>
          </ul>
          <span class="skip-hint">Edit each highlighted row to assign all 5 required segments, then submit again.</span>
        </div>
        <button class="skip-close" (click)="skippedProjections = []"><mat-icon>close</mat-icon></button>
      </div>

      <!-- GRAP 23 notice -->
      <div class="grap-notice">
        <mat-icon>info</mat-icon>
        <span>
          <strong>GRAP 23 (MPRA):</strong> Property rates are levied on the municipal valuation roll.
          Gross revenue = NumberOfProperties × AvgRatableValue × TariffRate / 1000.
          Net revenue = Gross − Exemptions − Rebates. All 6 required mSCOA segments (Item, Fund, Function, Region, Costing, Project) must be assigned before a projection can be submitted. MSC remains optional.
        </span>
      </div>

      <!-- Projections table -->
      <div class="card-container">
        <div class="card-title-bar">
          <h2><mat-icon>view_list</mat-icon> Property Rates Projections</h2>
          <span class="record-count">{{projections.length}} records</span>
        </div>
        <div class="card-body" *ngIf="projections.length; else noData">
          <table class="data-table">
            <thead>
              <tr>
                <th>Property Category</th>
                <th>Service</th>
                <th class="text-right">Properties</th>
                <th class="text-right">Avg Ratable Value</th>
                <th class="text-right">Rate /1000</th>
                <th class="text-right">Gross Revenue</th>
                <th class="text-right">Net Revenue (Y1)</th>
                <th class="text-right">Y2</th>
                <th class="text-right">Y3</th>
                <th>Budget PPID(s)</th>
                <th>Full mSCOA Descriptions</th>
                <th>Status</th>
                <th>Actions</th>
              </tr>
            </thead>
            <tbody>
              <tr *ngFor="let p of projections"
                  (click)="toggleExpand(p.id)"
                  [class.row-expanded]="expandedId === p.id"
                  [class.row-mscooa-incomplete]="p.status === 'Draft' && getMissingSegments(p).length > 0"
                  [title]="p.status === 'Draft' && getMissingSegments(p).length > 0 ? 'Missing mSCOA segments: ' + getMissingSegments(p).join(', ') : ''"
                  style="cursor:pointer">
                <td class="fw-600">
                  <span class="cat-badge" [ngClass]="'cat-' + p.propertyCategory.toLowerCase()">{{p.propertyCategory}}</span>
                </td>
                <td>{{p.serviceCategoryName || '—'}}</td>
                <td class="text-right mono">{{p.numberOfProperties | number}}</td>
                <td class="text-right mono">{{formatCurrency(p.avgRatableValue)}}</td>
                <td class="text-right mono">{{p.tariffRatePerThousand | number:'1.4-4'}}</td>
                <td class="text-right mono">{{formatCurrency(p.grossRevenue)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(p.year1Amount)}}</td>
                <td class="text-right mono">{{formatCurrency(p.year2Amount)}}</td>
                <td class="text-right mono">{{formatCurrency(p.year3Amount)}}</td>
                <td class="mono ppid-cell">
                  <span *ngIf="p.budgetPpids?.length; else noBudgetPpid">{{formatBudgetPpids(p.budgetPpids)}}</span>
                  <ng-template #noBudgetPpid><span class="text-muted">No matching budget line</span></ng-template>
                </td>
                <td>
                  <div class="scoa-description-list">
                    <div><strong>Item:</strong> {{p.scoaItemDescription || 'Not assigned'}}</div>
                    <div><strong>Fund:</strong> {{p.scoaFundDescription || 'Not assigned'}}</div>
                    <div><strong>Function:</strong> {{p.scoaFunctionDescription || 'Not assigned'}}</div>
                    <div><strong>Region:</strong> {{p.scoaRegionDescription || 'Not assigned'}}</div>
                    <div><strong>Costing:</strong> {{p.scoaCostingDescription || 'Not assigned'}}</div>
                    <div><strong>Project:</strong> {{p.scoaProjectDescription || 'Not assigned'}}</div>
                    <div><strong>MSC:</strong> {{p.scoaMscDescription || 'Not assigned'}}</div>
                  </div>
                </td>
                <td><span class="status-badge" [ngClass]="'status-' + p.status.toLowerCase()">{{p.status}}</span></td>
                <td>
                  <div class="action-btns">
                    <button class="btn-icon"
                            *ngIf="p.status === 'Draft'"
                            (click)="submitProjection(p.id); $event.stopPropagation()"
                            [disabled]="getMissingSegments(p).length > 0"
                            [class.btn-icon-disabled]="getMissingSegments(p).length > 0"
                            [title]="getMissingSegments(p).length > 0 ? 'Missing mSCOA segments — assign all 6 required segments first (' + getMissingSegments(p).join(', ') + ')' : 'Submit for approval'">
                      <mat-icon>send</mat-icon>
                    </button>
                    <button class="btn-icon btn-approve" *ngIf="p.status === 'Submitted'" (click)="approveProjection(p.id); $event.stopPropagation()" title="Approve (BILB2)"><mat-icon>check_circle</mat-icon></button>
                    <button class="btn-icon" *ngIf="p.status === 'Draft' || p.status === 'ReturnedForCorrection'" (click)="openEditDialog(p); $event.stopPropagation()" title="Edit"><mat-icon>edit</mat-icon></button>
                  </div>
                </td>
              </tr>
            </tbody>
            <tfoot *ngIf="projections.length > 1">
              <tr class="total-row">
                <td class="fw-600" colspan="5">TOTAL</td>
                <td class="text-right mono fw-600">{{formatCurrency(totalGross)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(totalNet)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(totalY2)}}</td>
                <td class="text-right mono fw-600">{{formatCurrency(totalY3)}}</td>
                <td colspan="4"></td>
              </tr>
            </tfoot>
          </table>
          <div class="monthly-expand" *ngIf="expandedId">
            <h3>Monthly Cash Flow — Year 1</h3>
            <div class="monthly-grid">
              <div class="month-cell" *ngFor="let m of getMonthlyData()">
                <div class="month-label">{{m.label}}</div>
                <div class="month-bar-wrap">
                  <div class="month-bar" [style.height.%]="m.pct"></div>
                </div>
                <div class="month-amount mono">{{formatCurrency(m.amount)}}</div>
              </div>
            </div>
          </div>
        </div>
        <ng-template #noData>
          <div class="empty-state">
            <mat-icon>home_work</mat-icon>
            <p>No property rates projections yet. Click <strong>New Projection</strong> to add one per property category.</p>
          </div>
        </ng-template>
      </div>

      <!-- ─── Hidden file input for import ──────────────────────────────────── -->
      <input #importFileInput type="file" accept=".csv,.xlsx" style="display:none" (change)="handleFileSelect($event)">

      <!-- ─── Import Dialog ───────────────────────────────────────────────── -->
      <div class="dialog-overlay" *ngIf="showImportDialog" (click)="closeImportDialog()">
        <div class="dialog-panel wide" style="width:1100px" (click)="$event.stopPropagation()">
          <div class="dialog-header">
            <h2><mat-icon>upload_file</mat-icon> Import from Valuation Roll (CSV / Excel)</h2>
            <button class="btn-icon" (click)="closeImportDialog()"><mat-icon>close</mat-icon></button>
          </div>
          <div class="dialog-body">

            <!-- Step 1: select context + file -->
            <div *ngIf="importStep === 'select'">
              <div class="import-info-box">
                <mat-icon>info</mat-icon>
                <div>
                  <strong>Expected columns (any order, case-insensitive):</strong>
                  <code>PropertyCategory, NumberOfProperties, AvgRatableValue, TariffRatePerThousand, Exemptions, Rebates</code><br>
                  Valid categories: <em>Residential, Commercial, Industrial, Agricultural, NGO, Government</em>
                </div>
              </div>
              <div class="form-grid" style="margin-bottom:20px">
                <div class="form-group">
                  <label>Financial Year *</label>
                  <select [(ngModel)]="importFyId">
                    <option [ngValue]="null" disabled>Select year…</option>
                    <option *ngFor="let fy of financialYears" [ngValue]="fy.id">{{fy.yearCode}}</option>
                  </select>
                </div>
                <div class="form-group">
                  <label>Service Category *</label>
                  <select [(ngModel)]="importServiceId">
                    <option [ngValue]="null" disabled>Select category…</option>
                    <option *ngFor="let s of ratesServiceCategories" [ngValue]="s.id">{{s.name}}</option>
                  </select>
                </div>
              </div>
              <div class="import-drop-zone" (click)="importFileInput.click()">
                <mat-icon>cloud_upload</mat-icon>
                <p>Click to choose a <strong>.csv</strong> or <strong>.xlsx</strong> file</p>
                <p class="drop-hint">Tip: the expected column layout matches the header row above</p>
              </div>
              <div class="import-error" *ngIf="importError">
                <mat-icon>error</mat-icon> {{importError}}
              </div>
            </div>

            <!-- Step 2: preview parsed rows -->
            <div *ngIf="importStep === 'preview'">
              <div class="import-summary-bar">
                <span class="imp-stat imp-file"><mat-icon>description</mat-icon> {{importPreview?.fileName}}</span>
                <span class="imp-stat imp-total"><mat-icon>table_rows</mat-icon> {{importPreview?.totalRows}} rows</span>
                <span class="imp-stat imp-ok"><mat-icon>check_circle</mat-icon> {{importPreview?.validRows}} valid</span>
                <span class="imp-stat imp-err" *ngIf="importPreview?.invalidRows"><mat-icon>error</mat-icon> {{importPreview?.invalidRows}} invalid (will be skipped)</span>
              </div>
              <div class="import-error" *ngIf="importError">
                <mat-icon>error</mat-icon> {{importError}}
              </div>
              <div style="overflow-x:auto;max-height:380px;overflow-y:auto;margin-top:12px">
                <table class="data-table">
                  <thead>
                    <tr>
                      <th>#</th>
                      <th>Category</th>
                      <th class="text-right">Properties</th>
                      <th class="text-right">Avg Ratable Value</th>
                      <th class="text-right">Rate /1000</th>
                      <th class="text-right">Exemptions</th>
                      <th class="text-right">Rebates</th>
                      <th class="text-right">Gross Revenue</th>
                      <th>Status</th>
                    </tr>
                  </thead>
                  <tbody>
                    <tr *ngFor="let r of importPreview?.rows" [class.row-invalid]="!r.isValid" [class.row-valid]="r.isValid">
                      <td class="mono">{{r.rowNumber}}</td>
                      <td>
                        <span class="cat-badge" [ngClass]="r.isValid ? 'cat-' + r.propertyCategory.toLowerCase() : ''">{{r.propertyCategory || '—'}}</span>
                      </td>
                      <td class="text-right mono">{{r.numberOfProperties | number}}</td>
                      <td class="text-right mono">{{formatCurrency(r.avgRatableValue)}}</td>
                      <td class="text-right mono">{{r.tariffRatePerThousand | number:'1.4-4'}}</td>
                      <td class="text-right mono">{{formatCurrency(r.exemptions)}}</td>
                      <td class="text-right mono">{{formatCurrency(r.rebates)}}</td>
                      <td class="text-right mono fw-600">{{formatCurrency(r.numberOfProperties * r.avgRatableValue * r.tariffRatePerThousand / 1000)}}</td>
                      <td>
                        <span *ngIf="r.isValid" class="status-badge status-approved">✓ Valid</span>
                        <span *ngIf="!r.isValid" class="status-badge status-returnedForCorrection" [title]="r.error">⚠ {{r.error}}</span>
                      </td>
                    </tr>
                  </tbody>
                </table>
              </div>
            </div>

            <!-- Step 3: done -->
            <div *ngIf="importStep === 'done'" class="import-done">
              <mat-icon class="done-icon">check_circle</mat-icon>
              <h3>Import Complete</h3>
              <p>Created: <strong>{{importResult?.imported}}</strong> &nbsp;|&nbsp; Updated: <strong>{{importResult?.updated}}</strong> &nbsp;|&nbsp; Skipped (invalid): <strong>{{importResult?.skipped}}</strong></p>
            </div>
          </div>

          <div class="dialog-footer">
            <button class="btn-secondary" (click)="closeImportDialog()">{{importStep === 'done' ? 'Close' : 'Cancel'}}</button>
            <button *ngIf="importStep === 'preview'" class="btn-secondary" (click)="importStep = 'select'; importError = null">
              <mat-icon>arrow_back</mat-icon> Back
            </button>
            <button *ngIf="importStep === 'preview'" class="btn-primary"
              (click)="confirmImport()"
              [disabled]="importing || !importPreview?.validRows">
              <mat-icon>save</mat-icon> {{importing ? 'Importing…' : 'Confirm Import (' + importPreview?.validRows + ' rows)'}}
            </button>
          </div>
        </div>
      </div>

      <!-- ─── Entry / Edit Dialog ─────────────────────────────────────────── -->
      <div class="dialog-overlay" *ngIf="showDialog" (click)="closeDialog()">
        <div class="dialog-panel wide" (click)="$event.stopPropagation()">
          <div class="dialog-header">
            <h2>{{editId ? 'Edit' : 'New'}} Property Rates Projection — GRAP 23</h2>
            <button class="btn-icon" (click)="closeDialog()"><mat-icon>close</mat-icon></button>
          </div>
          <div class="dialog-body">

            <!-- Step 1: Valuation inputs -->
            <div class="section-heading"><mat-icon>domain</mat-icon> Valuation Roll Inputs</div>
            <div class="form-grid">
              <div class="form-group">
                <label>Financial Year *</label>
                <select [(ngModel)]="form.financialYearId" (ngModelChange)="onFinancialYearChange()">
                  <option [ngValue]="null" disabled>Select year…</option>
                  <option *ngFor="let fy of financialYears" [ngValue]="fy.id">{{fy.yearCode}}</option>
                </select>
              </div>
              <div class="form-group">
                <label>Service Category *</label>
                <select [(ngModel)]="form.serviceCategoryId">
                  <option [ngValue]="null" disabled>Select category…</option>
                  <option *ngFor="let s of ratesServiceCategories" [ngValue]="s.id">{{s.name}}</option>
                </select>
              </div>
              <div class="form-group">
                <label>Property Category *</label>
                <select [(ngModel)]="form.propertyCategory" (ngModelChange)="recalculate()">
                  <option value="" disabled>Select category…</option>
                  <option *ngFor="let c of propertyCategories" [value]="c.value">{{c.label}}</option>
                </select>
              </div>
              <div class="form-group">
                <label>Number of Properties *</label>
                <input type="number" min="0" [(ngModel)]="form.numberOfProperties" (input)="recalculate()" placeholder="e.g. 12000">
              </div>
              <div class="form-group">
                <label>Avg Ratable Value (R) *</label>
                <input type="number" min="0" [(ngModel)]="form.avgRatableValue" (input)="recalculate()" placeholder="e.g. 850000">
              </div>
              <div class="form-group">
                <label>Tariff Rate per R1 000 *</label>
                <input type="number" min="0" step="0.0001" [(ngModel)]="form.tariffRatePerThousand" (input)="recalculate()" placeholder="e.g. 6.5432">
              </div>
              <div class="form-group">
                <label>Exemptions (R)</label>
                <input type="number" min="0" [(ngModel)]="form.exemptions" (input)="recalculate()" placeholder="0">
              </div>
              <div class="form-group">
                <label>Rebates (R)</label>
                <input type="number" min="0" [(ngModel)]="form.rebates" (input)="recalculate()" placeholder="0">
              </div>
              <div class="form-group">
                <label>Y2 Growth Rate %</label>
                <input type="number" step="0.1" [(ngModel)]="form.growthRateY2" placeholder="5.5">
              </div>
              <div class="form-group">
                <label>Y3 Growth Rate %</label>
                <input type="number" step="0.1" [(ngModel)]="form.growthRateY3" placeholder="5.5">
              </div>
            </div>

            <!-- Live GRAP 23 calculation preview -->
            <div class="calc-preview" *ngIf="preview.grossRevenue > 0">
              <div class="calc-title"><mat-icon>calculate</mat-icon> GRAP 23 Calculation Preview</div>
              <div class="calc-formula">
                Gross = {{form.numberOfProperties | number}} × {{formatCurrency(form.avgRatableValue)}} × {{form.tariffRatePerThousand}} / 1 000
              </div>
              <div class="calc-row">
                <div class="calc-item">
                  <div class="calc-label">Gross Revenue</div>
                  <div class="calc-value">{{formatCurrency(preview.grossRevenue)}}</div>
                </div>
                <div class="calc-sep">−</div>
                <div class="calc-item">
                  <div class="calc-label">Exemptions</div>
                  <div class="calc-value text-amber">{{formatCurrency(form.exemptions || 0)}}</div>
                </div>
                <div class="calc-sep">−</div>
                <div class="calc-item">
                  <div class="calc-label">Rebates</div>
                  <div class="calc-value text-amber">{{formatCurrency(form.rebates || 0)}}</div>
                </div>
                <div class="calc-sep">=</div>
                <div class="calc-item highlight">
                  <div class="calc-label">Net Revenue (Y1)</div>
                  <div class="calc-value text-green">{{formatCurrency(preview.netRevenue)}}</div>
                </div>
                <div class="calc-item">
                  <div class="calc-label">Y2 ({{form.growthRateY2 || 5.5}}%)</div>
                  <div class="calc-value">{{formatCurrency(preview.year2)}}</div>
                </div>
                <div class="calc-item">
                  <div class="calc-label">Y3 ({{form.growthRateY3 || 5.5}}%)</div>
                  <div class="calc-value">{{formatCurrency(preview.year3)}}</div>
                </div>
              </div>
            </div>

            <!-- Step 2: mSCOA segments -->
            <div class="section-heading"><mat-icon>code</mat-icon> mSCOA 7-Segment Assignment
              <span class="seg-valid" *ngIf="mandatorySegmentsValid"><mat-icon>check_circle</mat-icon> Required segments assigned</span>
              <span class="seg-invalid" *ngIf="!mandatorySegmentsValid"><mat-icon>warning</mat-icon> Item, Fund, Function, Region, Costing &amp; Project required</span>
            </div>
            <div class="form-grid">
              <div class="form-group" [class.field-required]="!form.scoaItemId">
                <label>Item Segment * <span class="seg-label">mSCOA.Item</span></label>
                <input matInput placeholder="Type at least 2 characters" [(ngModel)]="scoaQueries.item"
                  (ngModelChange)="searchScoa('item', $event)" [matAutocomplete]="itemAuto">
                <mat-autocomplete #itemAuto="matAutocomplete" (optionSelected)="selectScoa('item', $event)">
                  <mat-option *ngFor="let s of scoaItems" [value]="s">{{s.code}} — {{s.description}}</mat-option>
                </mat-autocomplete>
              </div>
              <div class="form-group" [class.field-required]="!form.scoaFundId">
                <label>Fund Segment * <span class="seg-label">mSCOA.Fund</span></label>
                <input matInput placeholder="Type at least 2 characters" [(ngModel)]="scoaQueries.fund"
                  (ngModelChange)="searchScoa('fund', $event)" [matAutocomplete]="fundAuto">
                <mat-autocomplete #fundAuto="matAutocomplete" (optionSelected)="selectScoa('fund', $event)">
                  <mat-option *ngFor="let s of scoaFunds" [value]="s">{{s.code}} — {{s.description}}</mat-option>
                </mat-autocomplete>
              </div>
              <div class="form-group" [class.field-required]="!form.scoaFunctionId">
                <label>Function Segment * <span class="seg-label">mSCOA.Function</span></label>
                <input matInput placeholder="Type at least 2 characters" [(ngModel)]="scoaQueries.function"
                  (ngModelChange)="searchScoa('function', $event)" [matAutocomplete]="functionAuto">
                <mat-autocomplete #functionAuto="matAutocomplete" (optionSelected)="selectScoa('function', $event)">
                  <mat-option *ngFor="let s of scoaFunctions" [value]="s">{{s.code}} — {{s.description}}</mat-option>
                </mat-autocomplete>
              </div>
              <div class="form-group" [class.field-required]="!form.scoaRegionId">
                <label>Region Segment * <span class="seg-label">mSCOA.Region</span></label>
                <input matInput placeholder="Type at least 2 characters" [(ngModel)]="scoaQueries.region"
                  (ngModelChange)="searchScoa('region', $event)" [matAutocomplete]="regionAuto">
                <mat-autocomplete #regionAuto="matAutocomplete" (optionSelected)="selectScoa('region', $event)">
                  <mat-option *ngFor="let s of scoaRegions" [value]="s">{{s.code}} — {{s.description}}</mat-option>
                </mat-autocomplete>
              </div>
              <div class="form-group" [class.field-required]="!form.scoaCostingId">
                <label>Costing Segment * <span class="seg-label">mSCOA.Costing</span></label>
                <input matInput placeholder="Type at least 2 characters" [(ngModel)]="scoaQueries.costing"
                  (ngModelChange)="searchScoa('costing', $event)" [matAutocomplete]="costingAuto">
                <mat-autocomplete #costingAuto="matAutocomplete" (optionSelected)="selectScoa('costing', $event)">
                  <mat-option *ngFor="let s of scoaCostings" [value]="s">{{s.code}} — {{s.description}}</mat-option>
                </mat-autocomplete>
              </div>
              <div class="form-group">
                <label>Project Segment * <span class="seg-label">mSCOA.Project</span></label>
                <input matInput placeholder="Type at least 2 characters" [(ngModel)]="scoaQueries.project"
                  (ngModelChange)="searchScoa('project', $event)" [matAutocomplete]="projectAuto">
                <mat-autocomplete #projectAuto="matAutocomplete" (optionSelected)="selectScoa('project', $event)">
                  <mat-option *ngFor="let s of scoaProjects" [value]="s">{{s.code}} — {{s.description}}</mat-option>
                </mat-autocomplete>
              </div>
              <div class="form-group">
                <label>Msc Segment <span class="seg-label seg-opt">optional</span></label>
                <select [(ngModel)]="form.scoaMscId">
                  <option [ngValue]="null">— Not assigned —</option>
                  <option *ngFor="let s of scoaMscs" [ngValue]="s.id">{{s.code}} — {{s.description}}</option>
                </select>
              </div>
            </div>
          </div>
          <!-- Deduction overrun warning -->
          <div class="deduction-error" *ngIf="deductionsExceedGross">
            <mat-icon>error</mat-icon>
            <span>Exemptions + Rebates exceed Gross Revenue. Reduce deductions or increase the tariff / ratable values before saving.</span>
          </div>
          <!-- API error message -->
          <div class="deduction-error" *ngIf="saveError">
            <mat-icon>error</mat-icon>
            <span>{{saveError}}</span>
          </div>
          <div class="dialog-footer">
            <button class="btn-secondary" (click)="closeDialog()">Cancel</button>
            <button class="btn-primary" (click)="saveProjection()" [disabled]="saving || !formValid || deductionsExceedGross">
              <mat-icon>save</mat-icon> {{saving ? 'Saving…' : (editId ? 'Update Projection' : 'Save Projection')}}
            </button>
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
    .header-actions { display: flex; gap: 10px; flex-wrap: wrap; }

    .btn-primary { display: flex; align-items: center; gap: 6px; padding: 10px 20px; background: #0f2b46; color: white; border: none; border-radius: 8px; font-size: 13px; font-weight: 600; cursor: pointer; }
    .btn-primary:hover { background: #1a3a5c; }
    .btn-primary:disabled { opacity: 0.6; cursor: not-allowed; }
    .btn-primary mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .btn-secondary { display: flex; align-items: center; gap: 6px; padding: 10px 20px; background: white; color: #64748b; border: 1px solid #e2e8f0; border-radius: 8px; font-size: 13px; font-weight: 500; cursor: pointer; }
    .btn-secondary:hover { background: #f8fafc; }
    .btn-secondary:disabled { opacity: 0.5; cursor: not-allowed; }
    .btn-secondary mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .btn-icon { background: none; border: none; cursor: pointer; color: #64748b; padding: 4px; border-radius: 6px; display: flex; align-items: center; }
    .btn-icon:hover { background: #f1f5f9; color: #1e293b; }
    .btn-icon mat-icon { font-size: 18px; width: 18px; height: 18px; }
    .btn-approve { color: #2e7d32; } .btn-approve:hover { background: #e8f5e9 !important; }

    .kpi-row { display: grid; grid-template-columns: repeat(4, 1fr); gap: 12px; margin-bottom: 24px; }
    @media (max-width: 900px) { .kpi-row { grid-template-columns: repeat(2, 1fr); } }
    .kpi-card { background: white; border: 1px solid #e8ecf1; border-radius: 12px; padding: 16px; display: flex; align-items: flex-start; gap: 12px; box-shadow: 0 1px 3px rgba(15,43,70,0.04); }
    .kpi-icon-wrap { width: 40px; height: 40px; border-radius: 10px; display: flex; align-items: center; justify-content: center; flex-shrink: 0; }
    .kpi-icon-wrap.icon-purple { background: #f3e5f5; color: #6a1b9a; }
    .kpi-icon-wrap.icon-blue { background: #e3f2fd; color: #1565c0; }
    .kpi-icon-wrap.icon-green { background: #e8f5e9; color: #2e7d32; }
    .kpi-icon-wrap.icon-teal { background: #e0f2f1; color: #00695c; }
    .kpi-icon-wrap mat-icon { font-size: 22px; width: 22px; height: 22px; }
    .kpi-content { min-width: 0; }
    .kpi-label { font-size: 11px; color: #64748b; font-weight: 600; text-transform: uppercase; letter-spacing: 0.5px; }
    .kpi-value { font-size: 20px; font-weight: 700; color: #1e293b; font-family: 'SF Mono', ui-monospace, monospace; }
    .kpi-sub { font-size: 11px; color: #94a3b8; }

    .grap-notice { display: flex; align-items: flex-start; gap: 10px; background: #f3e5f5; border: 1px solid #ce93d8; border-radius: 10px; padding: 12px 16px; margin-bottom: 20px; font-size: 12px; color: #4a148c; line-height: 1.6; }
    .grap-notice mat-icon { font-size: 18px; width: 18px; height: 18px; flex-shrink: 0; margin-top: 1px; }

    .card-container { background: white; border: 1px solid #e8ecf1; border-radius: 12px; box-shadow: 0 1px 3px rgba(15,43,70,0.04); margin-bottom: 16px; overflow: hidden; }
    .card-title-bar { display: flex; align-items: center; justify-content: space-between; padding: 16px 20px; border-bottom: 1px solid #e8ecf1; }
    .card-title-bar h2 { font-size: 15px; font-weight: 600; color: #1e293b; margin: 0; display: flex; align-items: center; gap: 8px; }
    .card-title-bar h2 mat-icon { font-size: 20px; width: 20px; height: 20px; color: #ab47bc; }
    .card-body { padding: 20px; overflow-x: auto; }
    .record-count { font-size: 12px; color: #94a3b8; background: #f1f5f9; padding: 4px 10px; border-radius: 12px; }

    .data-table { width: 100%; border-collapse: collapse; font-size: 13px; }
    .data-table th { padding: 10px 12px; text-align: left; font-weight: 600; color: #64748b; border-bottom: 2px solid #e8ecf1; font-size: 11px; text-transform: uppercase; letter-spacing: 0.5px; white-space: nowrap; }
    .data-table td { padding: 10px 12px; border-bottom: 1px solid #f1f5f9; color: #1e293b; }
    .data-table tr:hover td { background: #f8fafc; }
    .total-row td { background: #f8fafc; border-top: 2px solid #e8ecf1; border-bottom: none; font-weight: 600; }
    .text-right { text-align: right !important; }
    .fw-600 { font-weight: 600; }
    .mono { font-family: 'SF Mono', ui-monospace, monospace; font-size: 12px; }

    .cat-badge { padding: 3px 10px; border-radius: 20px; font-size: 11px; font-weight: 700; text-transform: uppercase; letter-spacing: 0.5px; }
    .cat-residential { background: #e3f2fd; color: #1565c0; }
    .cat-commercial { background: #fff3e0; color: #e65100; }
    .cat-industrial { background: #fce4ec; color: #880e4f; }
    .cat-agricultural { background: #e8f5e9; color: #1b5e20; }
    .cat-ngo { background: #f3e5f5; color: #6a1b9a; }
    .cat-government { background: #e0f2f1; color: #006064; }

    .scoa-tags { display: flex; gap: 4px; flex-wrap: wrap; }
    .scoa-tag { background: #e3f2fd; color: #1565c0; padding: 2px 6px; border-radius: 4px; font-size: 10px; font-weight: 600; font-family: monospace; }
    .ppid-cell { min-width: 130px; max-width: 210px; overflow-wrap: anywhere; }
    .scoa-description-list { min-width: 280px; max-width: 430px; font-size: 11px; line-height: 1.45; }
    .scoa-description-list > div { padding: 1px 0; overflow-wrap: anywhere; }
    .scoa-description-list strong { color: #475569; }
    .scoa-missing { background: #ffebee; color: #c62828; padding: 2px 6px; border-radius: 4px; font-size: 11px; font-weight: 700; }
    .status-badge { padding: 3px 10px; border-radius: 20px; font-size: 11px; font-weight: 600; }
    .status-draft { background: #f1f5f9; color: #64748b; }
    .status-submitted { background: #fff3e0; color: #e65100; }
    .status-approved { background: #e8f5e9; color: #1b5e20; }
    .status-returnedForCorrection, .status-returnedforcorrection { background: #ffebee; color: #c62828; }
    .action-btns { display: flex; gap: 4px; }
    .empty-state { text-align: center; padding: 48px 20px; color: #94a3b8; }
    .empty-state mat-icon { font-size: 40px; width: 40px; height: 40px; color: #cbd5e1; margin-bottom: 8px; }
    .empty-state p { margin: 0; font-size: 14px; }

    /* Monthly cash-flow bar chart */
    .row-expanded td { background: #faf5ff !important; }
    .monthly-expand { margin-top: 16px; padding: 16px; background: #f8fafc; border: 1px solid #e8ecf1; border-radius: 10px; }
    .monthly-expand h3 { font-size: 14px; font-weight: 600; color: #1e293b; margin: 0 0 12px; }
    .monthly-grid { display: grid; grid-template-columns: repeat(12, 1fr); gap: 6px; }
    .month-cell { text-align: center; }
    .month-label { font-size: 10px; color: #64748b; font-weight: 600; text-transform: uppercase; margin-bottom: 4px; }
    .month-bar-wrap { height: 80px; display: flex; align-items: flex-end; justify-content: center; }
    .month-bar { width: 20px; background: linear-gradient(180deg, #6a1b9a, #ab47bc); border-radius: 3px 3px 0 0; min-height: 4px; transition: height 0.3s; }
    .month-amount { font-size: 9px; margin-top: 4px; }

    /* Dialog */
    .dialog-overlay { position: fixed; top: 0; left: 0; right: 0; bottom: 0; background: rgba(0,0,0,0.5); z-index: 1000; display: flex; align-items: center; justify-content: center; padding: 20px; }
    .dialog-panel { background: white; border-radius: 16px; width: 820px; max-width: 100%; max-height: 90vh; overflow-y: auto; box-shadow: 0 20px 60px rgba(0,0,0,0.15); display: flex; flex-direction: column; }
    .dialog-panel.wide { width: 920px; }
    .dialog-header { display: flex; justify-content: space-between; align-items: center; padding: 20px 24px; border-bottom: 1px solid #e8ecf1; flex-shrink: 0; }
    .dialog-header h2 { margin: 0; font-size: 18px; font-weight: 600; color: #1e293b; }
    .dialog-body { padding: 24px; overflow-y: auto; }
    .dialog-footer { display: flex; justify-content: flex-end; gap: 10px; padding: 16px 24px; border-top: 1px solid #e8ecf1; flex-shrink: 0; }

    .section-heading { display: flex; align-items: center; gap: 8px; font-size: 13px; font-weight: 700; color: #475569; text-transform: uppercase; letter-spacing: 0.5px; margin: 20px 0 14px; padding-bottom: 8px; border-bottom: 1px solid #e8ecf1; }
    .section-heading:first-child { margin-top: 0; }
    .section-heading mat-icon { font-size: 16px; width: 16px; height: 16px; color: #ab47bc; }
    .seg-valid { display: flex; align-items: center; gap: 4px; font-size: 11px; color: #2e7d32; background: #e8f5e9; padding: 2px 8px; border-radius: 12px; margin-left: auto; text-transform: none; letter-spacing: 0; font-weight: 600; }
    .seg-valid mat-icon { font-size: 14px; width: 14px; height: 14px; }
    .seg-invalid { display: flex; align-items: center; gap: 4px; font-size: 11px; color: #c62828; background: #ffebee; padding: 2px 8px; border-radius: 12px; margin-left: auto; text-transform: none; letter-spacing: 0; font-weight: 600; }
    .seg-invalid mat-icon { font-size: 14px; width: 14px; height: 14px; }

    .form-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 14px; }
    @media (max-width: 600px) { .form-grid { grid-template-columns: 1fr; } }
    .form-group { display: flex; flex-direction: column; gap: 4px; }
    .form-group label { font-size: 11px; font-weight: 600; color: #64748b; text-transform: uppercase; letter-spacing: 0.5px; display: flex; align-items: center; gap: 6px; }
    .form-group input, .form-group select { padding: 8px 12px; border: 1px solid #e2e8f0; border-radius: 8px; font-size: 13px; color: #1e293b; outline: none; }
    .form-group input:focus, .form-group select:focus { border-color: #0f2b46; }
    .field-required input, .field-required select { border-color: #f9a825; background: #fffde7; }
    .seg-label { font-size: 10px; background: #e3f2fd; color: #1565c0; padding: 1px 5px; border-radius: 4px; text-transform: none; letter-spacing: 0; font-weight: 700; font-family: monospace; }
    .seg-opt { background: #f1f5f9; color: #94a3b8; }

    /* Calculation preview */
    .calc-preview { background: #f3e5f5; border: 1px solid #ce93d8; border-radius: 10px; padding: 14px 16px; margin: 4px 0 20px; }
    .calc-title { display: flex; align-items: center; gap: 6px; font-size: 12px; font-weight: 700; color: #6a1b9a; text-transform: uppercase; letter-spacing: 0.5px; margin-bottom: 8px; }
    .calc-title mat-icon { font-size: 16px; width: 16px; height: 16px; }
    .calc-formula { font-size: 12px; color: #7b1fa2; font-family: monospace; margin-bottom: 12px; }
    .calc-row { display: flex; align-items: flex-start; gap: 8px; flex-wrap: wrap; }
    .calc-item { text-align: center; min-width: 90px; }
    .calc-item.highlight { background: white; border-radius: 8px; padding: 6px 10px; border: 1px solid #ce93d8; }
    .calc-label { font-size: 10px; color: #7b1fa2; font-weight: 600; text-transform: uppercase; letter-spacing: 0.3px; margin-bottom: 3px; }
    .calc-value { font-size: 14px; font-weight: 700; color: #1e293b; font-family: 'SF Mono', ui-monospace, monospace; }
    .calc-sep { font-size: 20px; color: #9c27b0; font-weight: 700; line-height: 2.2; }
    .text-green { color: #2e7d32; }
    .text-amber { color: #e65100; }
    .deduction-error { display: flex; align-items: flex-start; gap: 8px; background: #ffebee; border: 1px solid #ef9a9a; border-radius: 8px; padding: 10px 14px; margin: 8px 24px 0; font-size: 12px; color: #c62828; line-height: 1.5; }
    .deduction-error mat-icon { font-size: 16px; width: 16px; height: 16px; flex-shrink: 0; margin-top: 1px; }

    /* mSCOA incomplete row highlight */
    .row-mscooa-incomplete td { background: #fffde7 !important; }
    .row-mscooa-incomplete:hover td { background: #fff9c4 !important; }

    /* Disabled submit icon button */
    .btn-icon-disabled { opacity: 0.45; cursor: not-allowed !important; }
    .btn-icon-disabled:hover { background: none !important; }

    /* Submit All skipped banner */
    .mscooa-warning-banner { display: flex; align-items: flex-start; gap: 10px; background: #fff3e0; border: 1px solid #ffb74d; border-radius: 10px; padding: 12px 16px; margin-bottom: 16px; font-size: 12px; color: #e65100; line-height: 1.6; position: relative; }
    .mscooa-warning-banner > mat-icon { font-size: 20px; width: 20px; height: 20px; flex-shrink: 0; margin-top: 1px; color: #f57c00; }
    .mscooa-warning-banner strong { font-weight: 700; }
    .skip-list { margin: 6px 0 4px 16px; padding: 0; font-size: 12px; }
    .skip-list li { margin-bottom: 2px; }
    .skip-hint { font-size: 11px; color: #bf360c; }
    .skip-close { background: none; border: none; cursor: pointer; color: #e65100; padding: 2px; border-radius: 4px; display: flex; align-items: center; margin-left: auto; flex-shrink: 0; align-self: flex-start; }
    .skip-close:hover { background: #ffe0b2; }

    /* Import dialog */
    .import-info-box { display: flex; gap: 10px; background: #e3f2fd; border: 1px solid #90caf9; border-radius: 8px; padding: 12px 14px; font-size: 12px; color: #1565c0; line-height: 1.7; margin-bottom: 18px; }
    .import-info-box mat-icon { font-size: 18px; width: 18px; height: 18px; flex-shrink: 0; margin-top: 1px; }
    .import-info-box code { display: inline-block; background: #bbdefb; border-radius: 4px; padding: 2px 6px; font-family: monospace; font-size: 11px; margin: 4px 0; }
    .import-drop-zone { border: 2px dashed #90caf9; border-radius: 12px; padding: 36px 20px; text-align: center; cursor: pointer; color: #1565c0; background: #f3f9ff; transition: background 0.15s; }
    .import-drop-zone:hover { background: #e3f2fd; }
    .import-drop-zone mat-icon { font-size: 40px; width: 40px; height: 40px; color: #42a5f5; margin-bottom: 8px; }
    .import-drop-zone p { margin: 4px 0; font-size: 14px; font-weight: 500; }
    .drop-hint { font-size: 12px; color: #64b5f6; font-weight: 400 !important; }
    .import-error { display: flex; align-items: flex-start; gap: 8px; background: #ffebee; border: 1px solid #ef9a9a; border-radius: 8px; padding: 10px 14px; margin-top: 12px; font-size: 12px; color: #c62828; }
    .import-error mat-icon { font-size: 16px; width: 16px; height: 16px; flex-shrink: 0; margin-top: 1px; }
    .import-summary-bar { display: flex; align-items: center; gap: 14px; flex-wrap: wrap; padding: 10px 14px; background: #f8fafc; border: 1px solid #e8ecf1; border-radius: 8px; font-size: 12px; }
    .imp-stat { display: flex; align-items: center; gap: 5px; font-weight: 600; }
    .imp-stat mat-icon { font-size: 16px; width: 16px; height: 16px; }
    .imp-file { color: #475569; }
    .imp-total { color: #1565c0; }
    .imp-ok { color: #2e7d32; }
    .imp-err { color: #c62828; }
    .row-valid td { background: #f9fff9; }
    .row-invalid td { background: #fff8f8; color: #9e9e9e; }
    .row-invalid .cat-badge { background: #f5f5f5; color: #9e9e9e; }
    .import-done { text-align: center; padding: 32px 20px; }
    .import-done .done-icon { font-size: 56px; width: 56px; height: 56px; color: #2e7d32; margin-bottom: 12px; }
    .import-done h3 { font-size: 20px; color: #1e293b; margin: 0 0 8px; }
    .import-done p { font-size: 14px; color: #475569; }
    .skip-close mat-icon { font-size: 18px; width: 18px; height: 18px; }
  `]
})
export class PropertyRatesPage implements OnInit {
  private readonly scoaSearch = new Subject<{ type: ScoaSearchType; term: string; year: string }>();

  projections: any[] = [];

  financialYears: FinancialYear[] = [];

  serviceCategories: ServiceCategory[] = [];

  scoaItems: ScoaSegment[] = [];

  scoaFunds: ScoaSegment[] = [];

  scoaFunctions: ScoaSegment[] = [];

  scoaRegions: ScoaSegment[] = [];

  scoaCostings: ScoaSegment[] = [];

  scoaProjects: ScoaSegment[] = [];

  scoaMscs: ScoaSegment[] = [];

  private budgetUsedScoaIds: Record<ScoaSearchType, Set<number>> = {
    item: new Set(), fund: new Set(), function: new Set(),
    region: new Set(), costing: new Set(), project: new Set()
  };

  scoaQueries: Record<ScoaSearchType, string | ScoaSegment> = {
    item: '', fund: '', function: '', region: '', costing: '', project: ''
  };

  propertyCategories = PROPERTY_CATEGORIES;

  showDialog = false;

  saving = false;

  saveError: string | null = null;

  editId: number | null = null;

  expandedId: number | null = null;

  form: any = this.blankForm();

  preview = { grossRevenue: 0, netRevenue: 0, year2: 0, year3: 0 };

  /** Projections skipped by the last "Submit All" due to incomplete mSCOA segments. */
  skippedProjections: { label: string; missing: string[] }[] = [];

  /** True when deductions exceed gross — blocks save and shows inline warning. */
  get deductionsExceedGross(): boolean {
    const gross = +(this.form.numberOfProperties || 0) * +(this.form.avgRatableValue || 0) * +(this.form.tariffRatePerThousand || 0) / 1000;
    const deductions = +(this.form.exemptions || 0) + +(this.form.rebates || 0);
    return gross > 0 && deductions > gross;
  }

  constructor(
    private api: ApiService,
    private constantsApi: ConstantsApiService,
    private cdr: ChangeDetectorRef
  ) {}

  ngOnInit() {
    this.scoaSearch.pipe(
      distinctUntilChanged((a, b) => a.type === b.type && a.term === b.term && a.year === b.year),
      switchMap(({ type, term, year }) => term.length < 2
        ? of({ type, rows: [] })
        : timer(300).pipe(
            switchMap(() => this.queryScoa(type, term, year)),
            catchError(() => {
              this.saveError = `Unable to search the ${type} segment.`;
              return of({ type, rows: [] });
            })
          )
      )
    ).subscribe(({ type, rows }: any) => {
      const allowedIds = this.budgetUsedScoaIds[type as ScoaSearchType];
      this.setScoaResults(type, this.toScoaSegments(rows).filter(row => allowedIds.has(row.id)));
      this.cdr.markForCheck();
    });
    this.loadData();
    this.api.getFinancialYears().subscribe(d => {
      this.financialYears = d;
      if (d.length && !this.form.financialYearId) this.form.financialYearId = d[0].id;
      this.cdr.markForCheck();
    });
    this.api.getServiceCategories().subscribe(d => { this.serviceCategories = d; this.cdr.markForCheck(); });
  }

  /**
   * Billing projections must use the official consolidated Const_SCOA tables,
   * not the obsolete /scoa/* lookup routes. Only enabled posting-level records
   * for the projection's financial year are valid for budget strings.
   */
  loadScoaSegments(hydrateSelected = false) {
    const contextVersion = ++this.scoaContextVersion;
    const financialYear = this.financialYears.find(y => y.id === this.form.financialYearId)?.yearCode || '';
    const selected = [
      ['item', this.form.scoaItemId, (id: number) => this.constantsApi.getScoaStructureConsolidatedById(id)],
      ['fund', this.form.scoaFundId, (id: number) => this.constantsApi.getScoaFundsConsolidatedById(id)],
      ['function', this.form.scoaFunctionId, (id: number) => this.constantsApi.getScoaFunctionConsolidatedById(id)],
      ['region', this.form.scoaRegionId, (id: number) => this.constantsApi.getScoaRegionalConsolidatedById(id)],
      ['costing', this.form.scoaCostingId, (id: number) => this.constantsApi.getScoaCostingConsolidatedById(id)],
      ['project', this.form.scoaProjectId, (id: number) => this.constantsApi.getScoaProjectConsolidatedById(id)],
    ] as const;
    const requests = (hydrateSelected ? selected : []).filter(([, id]) => !!id).map(([type, id, get]) =>
      get(id as number).pipe(catchError(() => of(null)), switchMap(row => of({ type, row })))
    );
    this.clearScoaSearches();
    for (const type of Object.keys(this.budgetUsedScoaIds) as ScoaSearchType[]) {
      this.budgetUsedScoaIds[type] = new Set();
    }
    this.scoaSearch.next({ type: 'item', term: '', year: financialYear });
    this.constantsApi.getBudgetUsedScoaSegments(financialYear).subscribe({
      next: data => {
        if (contextVersion !== this.scoaContextVersion) return;
        const rowsByType: Record<ScoaSearchType, any[]> = {
          item: data.items, fund: data.funds, function: data.functions,
          region: data.regions, costing: data.costings, project: data.projects
        };
        for (const type of Object.keys(rowsByType) as ScoaSearchType[]) {
          this.budgetUsedScoaIds[type] = new Set(this.toScoaSegments(rowsByType[type]).map(row => row.id));
        }
        this.scoaMscs = this.toScoaSegments(data.mscs);
        this.cdr.markForCheck();
      },
      error: () => {
        if (contextVersion !== this.scoaContextVersion) return;
        this.saveError = `Unable to load budget-used mSCOA segments for ${financialYear}.`;
        this.cdr.markForCheck();
      }
    });
    if (!requests.length) return;
    forkJoin(requests).subscribe({
      next: data => {
        if (contextVersion !== this.scoaContextVersion) return;
        data.forEach(({ type, row }) => {
          if (!row || row.finYearText !== financialYear) return;
          const segment = this.toScoaSegments([row])[0];
          this.setScoaResults(type, [segment]);
          this.scoaQueries[type] = this.scoaLabel(segment);
        });
        this.cdr.markForCheck();
      },
      error: () => {
        if (contextVersion !== this.scoaContextVersion) return;
        this.saveError = 'Unable to load the saved mSCOA selections.';
        this.cdr.markForCheck();
      }
    });
  }

  searchScoa(type: ScoaSearchType, value: string | ScoaSegment) {
    if (typeof value !== 'string') return;
    (this.form as any)[this.scoaIdField(type)] = null;
    const term = value.trim();
    const year = this.financialYears.find(y => y.id === this.form.financialYearId)?.yearCode || '';
    this.scoaSearch.next({ type, term, year });
  }

  selectScoa(type: ScoaSearchType, event: MatAutocompleteSelectedEvent) {
    const segment = event.option.value as ScoaSegment;
    (this.form as any)[this.scoaIdField(type)] = segment.id;
    this.scoaQueries[type] = this.scoaLabel(segment);
  }

  private queryScoa(type: ScoaSearchType, term: string, year: string) {
    const calls = {
      item: () => this.constantsApi.searchScoaStructureConsolidated(term, 'Yes', 50, year),
      fund: () => this.constantsApi.searchScoaFundsConsolidated(term, 50, year),
      function: () => this.constantsApi.searchScoaFunctionConsolidated(term, 50, year),
      region: () => this.constantsApi.searchScoaRegionalConsolidated(term, 50, year),
      costing: () => this.constantsApi.searchScoaCostingConsolidated(term, 50, year),
      project: () => this.constantsApi.searchScoaProjectConsolidated(term, year),
    };
    return calls[type]().pipe(switchMap(rows => of({ type, rows })));
  }

  private setScoaResults(type: ScoaSearchType, rows: ScoaSegment[]) {
    const fields: Record<ScoaSearchType, keyof PropertyRatesPage> = {
      item: 'scoaItems', fund: 'scoaFunds', function: 'scoaFunctions',
      region: 'scoaRegions', costing: 'scoaCostings', project: 'scoaProjects'
    };
    (this[fields[type]] as ScoaSegment[]) = rows;
  }

  private clearScoaSearches() {
    this.scoaItems = []; this.scoaFunds = []; this.scoaFunctions = [];
    this.scoaRegions = []; this.scoaCostings = []; this.scoaProjects = [];
    this.scoaQueries = { item: '', fund: '', function: '', region: '', costing: '', project: '' };
  }

  private scoaIdField(type: ScoaSearchType) {
    return `scoa${type.charAt(0).toUpperCase()}${type.slice(1)}Id`;
  }

  private scoaLabel(segment: ScoaSegment) {
    return `${segment.code} — ${segment.description}`;
  }

  private toScoaSegments(rows: any[]): ScoaSegment[] {
    return (rows || []).map(row => ({
      id: row.id ?? row.scoaID,
      code: row.code ?? row.scoaCode ?? row.ntScoaID ?? '',
      description: row.description ?? row.scoaShortDesc ?? row.scoaDesc ?? '',
      parentId: row.parentId ?? row.scoaParentID ?? null,
      level: row.level ?? row.levelID ?? 0,
      isActive: row.isActive ?? row.enabled !== false,
    }));
  }

  get ratesServiceCategories(): ServiceCategory[] {
    return this.serviceCategories.filter(s => s.type === 'PropertyRates' || s.type === 'propertyrates' || s.name.toLowerCase().includes('rate') || s.name.toLowerCase().includes('property'));
  }

  loadData() {
    this.api.getPropertyRatesProjections().subscribe(data => {
      this.projections = data || [];
      this.cdr.markForCheck();
    });
  }

  get draftProjections() { return this.projections.filter(p => p.status === 'Draft' || p.status === 'ReturnedForCorrection'); }

  get submittedProjections() { return this.projections.filter(p => p.status === 'Submitted'); }

  get totalProperties() { return this.projections.reduce((a, p) => a + (p.numberOfProperties || 0), 0); }

  get totalGross() { return this.projections.reduce((a, p) => a + (p.grossRevenue || 0), 0); }

  get totalNet() { return this.projections.reduce((a, p) => a + (p.year1Amount || p.netRevenue || 0), 0); }

  get totalY2() { return this.projections.reduce((a, p) => a + (p.year2Amount || 0), 0); }

  get totalY3() { return this.projections.reduce((a, p) => a + (p.year3Amount || 0), 0); }

  get mandatorySegmentsValid(): boolean {
    return !!(this.form.scoaItemId && this.form.scoaFundId && this.form.scoaFunctionId &&
      this.form.scoaRegionId && this.form.scoaCostingId && this.form.scoaProjectId);
  }

  /** Returns names of the 6 required mSCOA segments that are still unassigned on a projection. */
  getMissingSegments(p: any): string[] {
    const missing: string[] = [];
    if (!p.scoaItemId)     missing.push('Item');
    if (!p.scoaFundId)     missing.push('Fund');
    if (!p.scoaFunctionId) missing.push('Function');
    if (!p.scoaRegionId)   missing.push('Region');
    if (!p.scoaCostingId)  missing.push('Costing');
    if (!p.scoaProjectId)  missing.push('Project');
    return missing;
  }

  formatBudgetPpids(ppids: number[] | null | undefined): string {
    return ppids?.length ? ppids.join(', ') : '—';
  }

  isMscoaComplete(p: any): boolean {
    return this.getMissingSegments(p).length === 0;
  }

  get formValid(): boolean {
    return !!(this.form.financialYearId && this.form.serviceCategoryId && this.form.propertyCategory &&
      this.form.numberOfProperties > 0 && this.form.avgRatableValue > 0 && this.form.tariffRatePerThousand > 0);
  }

  blankForm() {
    return {
      financialYearId: null as number | null,
      serviceCategoryId: null as number | null,
      propertyCategory: '',
      numberOfProperties: null as number | null,
      avgRatableValue: null as number | null,
      tariffRatePerThousand: null as number | null,
      exemptions: 0,
      rebates: 0,
      growthRateY2: 5.5,
      growthRateY3: 5.5,
      scoaItemId: null as number | null,
      scoaFundId: null as number | null,
      scoaFunctionId: null as number | null,
      scoaRegionId: null as number | null,
      scoaCostingId: null as number | null,
      scoaProjectId: null as number | null,
      scoaMscId: null as number | null,
    };
  }

  openEntryDialog() {
    this.editId = null;
    this.form = this.blankForm();
    if (this.financialYears.length) this.form.financialYearId = this.financialYears[0].id;
    this.loadScoaSegments();
    if (this.ratesServiceCategories.length) this.form.serviceCategoryId = this.ratesServiceCategories[0].id;
    this.preview = { grossRevenue: 0, netRevenue: 0, year2: 0, year3: 0 };
    this.showDialog = true;
    this.cdr.markForCheck();
  }

  openEditDialog(p: any) {
    this.editId = p.id;
    this.form = {
      financialYearId: p.financialYearId,
      serviceCategoryId: p.serviceCategoryId,
      propertyCategory: p.propertyCategory,
      numberOfProperties: p.numberOfProperties,
      avgRatableValue: p.avgRatableValue,
      tariffRatePerThousand: p.tariffRatePerThousand,
      exemptions: p.exemptions ?? 0,
      rebates: p.rebates ?? 0,
      // growthRateY2/Y3 are now returned by the API; fall back to 5.5 for old records
      growthRateY2: p.growthRateY2 ?? 5.5,
      growthRateY3: p.growthRateY3 ?? 5.5,
      // mSCOA IDs are now returned by the API
      scoaItemId: p.scoaItemId ?? null,
      scoaFundId: p.scoaFundId ?? null,
      scoaFunctionId: p.scoaFunctionId ?? null,
      scoaRegionId: p.scoaRegionId ?? null,
      scoaCostingId: p.scoaCostingId ?? null,
      scoaProjectId: p.scoaProjectId ?? null,
      scoaMscId: p.scoaMscId ?? null,
    };
    this.recalculate();
    this.loadScoaSegments(true);
    this.showDialog = true;
    this.cdr.markForCheck();
  }

  closeDialog() { this.showDialog = false; this.saving = false; this.saveError = null; this.cdr.markForCheck(); }

  recalculate() {
    const n = +(this.form.numberOfProperties || 0);
    const v = +(this.form.avgRatableValue || 0);
    const r = +(this.form.tariffRatePerThousand || 0);
    const ex = +(this.form.exemptions || 0);
    const rb = +(this.form.rebates || 0);
    const gross = n * v * r / 1000;
    const net = Math.max(0, gross - ex - rb);
    const gy2 = 1 + (+(this.form.growthRateY2 || 5.5)) / 100;
    const gy3 = 1 + (+(this.form.growthRateY3 || 5.5)) / 100;
    this.preview = { grossRevenue: gross, netRevenue: net, year2: net * gy2, year3: net * gy2 * gy3 };
    this.cdr.markForCheck();
  }

  saveProjection() {
    if (!this.formValid || this.deductionsExceedGross) return;
    this.saving = true;
    this.saveError = null;
    this.api.createPropertyRatesProjection(this.form).subscribe({
      next: () => { this.saving = false; this.closeDialog(); this.loadData(); },
      error: (err: any) => {
        this.saving = false;
        // Surface the API validation message if available
        const msg = err?.error;
        this.saveError = typeof msg === 'string' ? msg : 'An error occurred. Please check your inputs and try again.';
        this.cdr.markForCheck();
      }
    });
  }

  submitProjection(id: number) {
    const p = this.projections.find(x => x.id === id);
    if (p && !this.isMscoaComplete(p)) return; // guarded by disabled state in template
    this.api.submitPropertyRatesProjection(id).subscribe({ next: () => this.loadData() });
  }

  approveProjection(id: number) {
    this.api.approvePropertyRatesProjection(id).subscribe({ next: () => this.loadData() });
  }

  submitAll() {
    const drafts = this.draftProjections;
    if (!drafts.length) return;

    // Pre-check mSCOA completeness — skip incomplete projections and report them
    const eligible = drafts.filter(p => this.isMscoaComplete(p));
    const skipped  = drafts.filter(p => !this.isMscoaComplete(p));
    this.skippedProjections = skipped.map(p => ({
      label: `${p.propertyCategory} (${p.serviceCategoryName || 'ID ' + p.id})`,
      missing: this.getMissingSegments(p),
    }));
    this.cdr.markForCheck();

    if (!eligible.length) return;

    let done = 0;
    eligible.forEach(p => {
      this.api.submitPropertyRatesProjection(p.id).subscribe({
        next: () => { done++; if (done === eligible.length) this.loadData(); },
      });
    });
  }

  approveAll() {
    const submitted = this.submittedProjections;
    let done = 0;
    if (!submitted.length) return;
    submitted.forEach(p => {
      this.api.approvePropertyRatesProjection(p.id).subscribe({ next: () => { done++; if (done === submitted.length) this.loadData(); } });
    });
  }

  toggleExpand(id: number) {
    this.expandedId = this.expandedId === id ? null : id;
    this.cdr.markForCheck();
  }

  getMonthlyData(): any[] {
    const p = this.projections.find(x => x.id === this.expandedId);
    if (!p) return [];
    const months = ['Jul','Aug','Sep','Oct','Nov','Dec','Jan','Feb','Mar','Apr','May','Jun'];
    const vals = [p.month01,p.month02,p.month03,p.month04,p.month05,p.month06,p.month07,p.month08,p.month09,p.month10,p.month11,p.month12];
    const max = Math.max(...vals.map((v: number) => v || 0), 1);
    return months.map((label, i) => ({ label, amount: vals[i] || 0, pct: ((vals[i] || 0) / max) * 100 }));
  }

  formatCurrency(v: number): string {
    if (!v) return 'R 0';
    const abs = Math.abs(v); const sign = v < 0 ? '-' : '';
    if (abs >= 1e9) return sign + 'R ' + (abs / 1e9).toFixed(1) + 'B';
    if (abs >= 1e6) return sign + 'R ' + (abs / 1e6).toFixed(1) + 'M';
    if (abs >= 1e3) return sign + 'R ' + (abs / 1e3).toFixed(0) + 'K';
    return sign + 'R ' + abs.toFixed(0);
  }

  // ── Import state ────────────────────────────────────────────────────────────
  showImportDialog = false;

  importStep: 'select' | 'preview' | 'done' = 'select';

  importFyId: number | null = null;

  importServiceId: number | null = null;

  importPreview: any = null;

  importResult: any = null;

  importError: string | null = null;

  importing = false;

  // ── Import methods ──────────────────────────────────────────────────────────
  openImportDialog() {
    this.showImportDialog = true;
    this.importStep = 'select';
    this.importPreview = null;
    this.importResult = null;
    this.importError = null;
    this.importing = false;
    if (this.financialYears.length && !this.importFyId) this.importFyId = this.financialYears[0].id;
    if (this.ratesServiceCategories.length && !this.importServiceId) this.importServiceId = this.ratesServiceCategories[0].id;
    this.cdr.markForCheck();
  }

  closeImportDialog() {
    this.showImportDialog = false;
    if (this.importStep === 'done') this.loadData();
    this.cdr.markForCheck();
  }

  handleFileSelect(event: Event) {
    const input = event.target as HTMLInputElement;
    const file = input?.files?.[0];
    if (!file) return;
    if (!this.importFyId || !this.importServiceId) {
      this.importError = 'Please select a Financial Year and Service Category before uploading a file.';
      this.cdr.markForCheck();
      return;
    }
    this.importError = null;
    this.api.previewPropertyRatesImport(file, this.importFyId, this.importServiceId).subscribe({
      next: (preview: any) => {
        this.importPreview = preview;
        this.importStep = 'preview';
        this.importError = null;
        input.value = '';
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        this.importError = typeof err?.error === 'string' ? err.error : 'Failed to parse file. Check the format and try again.';
        input.value = '';
        this.cdr.markForCheck();
      }
    });
  }

  confirmImport() {
    if (!this.importPreview || !this.importFyId || !this.importServiceId) return;
    this.importing = true;
    this.importError = null;
    const body = {
      financialYearId: this.importFyId,
      serviceCategoryId: this.importServiceId,
      fileName: this.importPreview.fileName,
      actedBy: 'system',
      rows: this.importPreview.rows,  // send all rows; server revalidates and skips invalid
    };
    this.api.confirmPropertyRatesImport(body).subscribe({
      next: (result: any) => {
        this.importResult = result;
        this.importStep = 'done';
        this.importing = false;
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        this.importError = typeof err?.error === 'string' ? err.error : 'Import failed. Please try again.';
        this.importing = false;
        this.cdr.markForCheck();
      }
    });
  }

  private scoaContextVersion = 0;

  onFinancialYearChange() {
    for (const type of ['item', 'fund', 'function', 'region', 'costing', 'project'] as ScoaSearchType[]) {
      (this.form as any)[this.scoaIdField(type)] = null;
    }
    this.form.scoaMscId = null;
    this.loadScoaSegments();
  }
}
