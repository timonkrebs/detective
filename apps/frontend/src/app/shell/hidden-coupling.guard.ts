import { inject } from '@angular/core';
import { Router, UrlTree } from '@angular/router';
import { map, Observable } from 'rxjs';

import { StatusService } from '../data/status.service';

// Without this analysis in the backend, the page is not in the menu. This is
// for those who open it by its address.
export function ensureHiddenCoupling(): Observable<boolean | UrlTree> {
  const router = inject(Router);

  return inject(StatusService)
    .loadStatus()
    .pipe(map((status) => status.hiddenCoupling || router.parseUrl('/graph')));
}
