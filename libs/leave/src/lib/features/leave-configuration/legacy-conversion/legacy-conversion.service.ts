import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { Observable, tap } from 'rxjs';

import { ConversionPreview, ConversionResult, ConversionStatus } from './legacy-conversion.models';

import { environment } from '../../../environment';
const BASE = `${environment.apiPrefix}/leave/legacy-conversion`;

/** The one-off conversion of the legacy EMS Leave Types and Leave Schemes. */
@Injectable({ providedIn: 'root' })
export class LegacyConversionService {
  private readonly http = inject(HttpClient);
  private readonly availableState = signal(false);

  /**
   * Whether the conversion can run (Leave Setup configured, no V2 Leave Types or Schemes yet). Drives the Legacy
   * Conversion tab and the shortcut on an empty Leave Types page; false until {@link refreshAvailability} answers.
   */
  readonly available = this.availableState.asReadonly();

  refreshAvailability(): void {
    this.status().subscribe({
      next: (status) => this.availableState.set(status.available),
      error: () => this.availableState.set(false),
    });
  }

  status(): Observable<ConversionStatus> {
    return this.http.get<ConversionStatus>(`${BASE}/status`);
  }

  preview(): Observable<ConversionPreview> {
    return this.http.get<ConversionPreview>(`${BASE}/preview`);
  }

  /** Runs the conversion; afterwards it is no longer available. */
  convert(absenceTypeIds: number[], schemeIds: number[]): Observable<ConversionResult> {
    return this.http
      .post<ConversionResult>(`${BASE}/convert`, { absenceTypeIds, schemeIds })
      .pipe(tap(() => this.availableState.set(false)));
  }
}
