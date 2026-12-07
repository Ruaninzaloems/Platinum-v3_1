import { HttpClient, HttpResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import { OPERATION_HEADER } from '../../../core/operation-progress';

import { TransactionListItem, UploadBatchType } from '../../workspace/workspace.models';

import { environment } from '../../../environment';
const BASE = `${environment.apiPrefix}/leave/bulk-upload`;

export type UploadType = 'LeaveRequest' | 'OpeningBalance' | 'Adjustment' | 'Encashment';

export const UPLOAD_TYPE_LABELS: Record<UploadType, string> = {
  LeaveRequest: 'Leave Requests',
  OpeningBalance: 'Opening Balances',
  Adjustment: 'Leave Adjustments',
  Encashment: 'Leave Encashments',
};

export interface UploadRow {
  rowNumber: number;
  employeeId: number | null;
  employeeName: string | null;
  description: string | null;
  status: 'Ready' | 'Error';
  errors: string[];
  warnings: string[];
  documentNumber: string | null;
}

export interface UploadPreview {
  type: UploadType;
  token: string;
  ready: number;
  errors: number;
  rows: UploadRow[];
}

/** A file imported as one bulk upload batch (BU-{uploadBatchId}), submitted for approval as a whole. */
export interface UploadResult {
  imported: number;
  preview: UploadPreview;
  uploadBatchId: number | null;
  /** The uploader was the only eligible approver at every level: approved and posted at once. */
  approvedAutomatically: boolean;
}

/** A bulk upload batch in the Uploaded batches list (GET /api/leave/workspace/batches). */
export interface UploadedBatch {
  batch: TransactionListItem;
  uploadType: UploadBatchType;
  uploadedBy: string | null;
  uploadedByMe: boolean;
  /** Still awaiting approval, and the user uploaded it or may upload its type. */
  canCancel: boolean;
}

/** Leave Management › Bulk Upload (/api/leave/bulk-upload). */
@Injectable({ providedIn: 'root' })
export class BulkUploadService {
  private readonly http = inject(HttpClient);

  /** The batches the user uploaded, and every batch of a type they may upload; newest first. */
  batches(): Observable<UploadedBatch[]> {
    return this.http.get<UploadedBatch[]>(`${environment.apiPrefix}/leave/workspace/batches`);
  }

  /** The transaction types the user may upload (the same permissions as the capture pages). */
  types(): Observable<UploadType[]> {
    return this.http.get<UploadType[]>(`${BASE}/types`);
  }

  template(type: UploadType): Observable<HttpResponse<Blob>> {
    return this.http.get(`${BASE}/${type}/template`, { observe: 'response', responseType: 'blob' });
  }

  /** Checks a completed template; nothing is saved. */
  preview(type: UploadType, file: File): Observable<UploadPreview> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<UploadPreview>(`${BASE}/${type}/preview`, form);
  }

  /** Checks the file again and returns its rows with errors or warnings as an Excel workbook; nothing is saved. */
  problems(type: UploadType, file: File): Observable<HttpResponse<Blob>> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post(`${BASE}/${type}/problems`, form, { observe: 'response', responseType: 'blob' });
  }

  /**
   * Imports the whole file as ONE batch submitted for approval at once (all or nothing), if its rows still match the
   * checked `token`. A refusal (400 or 409) carries the re-checked rows in `preview`.
   */
  import(type: UploadType, file: File, token: string, comment: string, operationId?: string): Observable<UploadResult> {
    const form = new FormData();
    form.append('file', file, file.name);
    form.append('token', token);
    if (comment.trim()) {
      form.append('comment', comment.trim());
    }
    // Names the request so its progress can be polled while it saves and submits every row.
    const headers = operationId ? { [OPERATION_HEADER]: operationId } : undefined;
    return this.http.post<UploadResult>(`${BASE}/${type}`, form, { headers });
  }
}
