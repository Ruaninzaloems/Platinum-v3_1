import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, catchError, forkJoin, map, switchMap, throwError } from 'rxjs';
import { environment } from '../../environment';
import {
  ConsumerCategoryFilter,
  ExternalConsumerCapabilities,
  ExternalConsumerCategory,
  ExternalConsumerCategoryDetail,
  ExternalConsumerReferenceData,
  ExternalConsumerService as ExternalConsumerServiceRecord,
  ExternalConsumerSnapshot,
  ExternalConsumerSummary,
  ExternalFinancialYear,
  ExternalList,
  ExternalProblem,
} from '../models/external-consumer.models';

/**
 * Consumer Data page data, sourced from the External Billing API through the .NET backend.
 * Errors are rethrown as ExternalProblem; callers show them and never substitute local data.
 */
@Injectable({ providedIn: 'root' })
export class ExternalConsumerService {
  private readonly http = inject(HttpClient);
  private readonly base = `${environment.apiPrefix}/api/billing-budget/external`;

  financialYears(): Observable<{ data: ExternalFinancialYear[] }> {
    return this.get('financial-years', {});
  }

  referenceData(financialYear: string): Observable<ExternalConsumerReferenceData> {
    return this.get('consumer-reference-data', { financialYear });
  }

  capabilities(financialYear: string): Observable<ExternalConsumerCapabilities> {
    return this.get('consumer-capabilities', { financialYear });
  }

  currentSnapshot(financialYear: string, referencePeriodStart?: string, referencePeriodEnd?: string): Observable<ExternalConsumerSnapshot> {
    return this.get('consumer-snapshots/current', { financialYear, referencePeriodStart, referencePeriodEnd });
  }

  /** All categories (every page) for the filter. */
  categories(financialYear: string, snapshotId: string, filter: ConsumerCategoryFilter = {}): Observable<ExternalList<ExternalConsumerCategory>> {
    return this.get('consumer-categories/all', { financialYear, snapshotId, ...filter });
  }

  category(financialYear: string, snapshotId: string, consumerCategoryId: string): Observable<ExternalConsumerCategoryDetail> {
    return this.get(`consumer-categories/${encodeURIComponent(consumerCategoryId)}`, { financialYear, snapshotId });
  }

  categoryServices(financialYear: string, snapshotId: string, consumerCategoryId: string, serviceCategoryId?: string)
    : Observable<ExternalList<ExternalConsumerServiceRecord>> {
    return this.get(`consumer-categories/${encodeURIComponent(consumerCategoryId)}/services`,
      { financialYear, snapshotId, serviceCategoryId });
  }

  summary(financialYear: string, snapshotId: string, filter: ConsumerCategoryFilter = {}): Observable<ExternalConsumerSummary> {
    return this.get('consumer-summary', { financialYear, snapshotId, ...filter });
  }

  /**
   * Loads a fresh snapshot, then categories and summary from that same snapshot so the table and KPIs agree.
   * On SNAPSHOT_EXPIRED the caller should simply call this again.
   */
  loadPage(financialYear: string, filter: ConsumerCategoryFilter = {}) {
    return this.currentSnapshot(financialYear).pipe(
      switchMap(snapshot => forkJoin({
        categories: this.categories(financialYear, snapshot.snapshotId, filter),
        summary: this.summary(financialYear, snapshot.snapshotId, filter),
      }).pipe(map(({ categories, summary }) => ({ snapshot, categories, summary })))),
    );
  }

  private get<T>(path: string, query: Record<string, string | boolean | undefined | null>): Observable<T> {
    let params = new HttpParams();
    for (const [k, v] of Object.entries(query)) {
      if (v !== undefined && v !== null && v !== '') params = params.set(k, String(v));
    }
    return this.http.get<T>(`${this.base}/${path}`, { params }).pipe(
      catchError((err: HttpErrorResponse) => throwError(() => toProblem(err))),
    );
  }
}

function toProblem(err: HttpErrorResponse): ExternalProblem {
  const body = err.error && typeof err.error === 'object' ? err.error as Partial<ExternalProblem> : {};
  return {
    ...body,
    status: body.status ?? err.status,
    title: body.title ?? 'Could not load consumer data',
    detail: body.detail ?? err.message,
  };
}
