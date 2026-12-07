import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import { environment } from '../../environment';
export interface DatabaseStatus {
  provider: 'SqlServer' | 'PostgreSql';
  connected: boolean;
  databaseName: string | null;
  serverVersion: string | null;
  error: string | null;
}

export interface SystemStatus {
  application: string;
  version: string;
  environment: string;
  database: DatabaseStatus;
}

@Injectable({ providedIn: 'root' })
export class SystemStatusService {
  private readonly http = inject(HttpClient);

  getStatus(): Observable<SystemStatus> {
    return this.http.get<SystemStatus>(`${environment.apiPrefix}/system/status`);
  }
}
