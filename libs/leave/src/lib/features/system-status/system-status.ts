import { Component, inject } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { SystemStatusService } from './system-status.service';

@Component({
  selector: 'app-system-status',
  imports: [MatCardModule, MatButtonModule],
  templateUrl: './system-status.html',
  styleUrl: './system-status.scss',
})
export class SystemStatusPage {
  private readonly systemStatus = inject(SystemStatusService);

  protected readonly status = rxResource({ stream: () => this.systemStatus.getStatus() });
}
