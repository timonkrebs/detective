import { HttpClient } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { Observable } from 'rxjs';

import { BugfixHotspot } from '../model/bugfix-hotspot';
import { Limits } from '../model/limits';

@Injectable({ providedIn: 'root' })
export class BugfixHotspotService {
  private http = inject(HttpClient);

  load(minFixes: number, limits: Limits): Observable<BugfixHotspot[]> {
    const params = { minFixes, ...limits };
    return this.http.get<BugfixHotspot[]>('/api/bugfix-hotspots', { params });
  }
}
