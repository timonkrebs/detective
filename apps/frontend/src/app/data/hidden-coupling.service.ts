import { HttpClient } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { Observable } from 'rxjs';

import { HiddenCoupling } from '../model/hidden-coupling';
import { Limits } from '../model/limits';

@Injectable({ providedIn: 'root' })
export class HiddenCouplingService {
  private http = inject(HttpClient);

  load(minTogether: number, limits: Limits): Observable<HiddenCoupling[]> {
    const params = { minTogether, ...limits };
    return this.http.get<HiddenCoupling[]>('/api/hidden-coupling', { params });
  }
}
