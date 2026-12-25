import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { map } from 'rxjs';

import { StatusService } from '../data/status.service';

// Without this analysis in the backend, the page is not in the menu. This is
// for those who open it by its address.
export function ensureAnalysis(
  analysis: 'hiddenCoupling' | 'bugfixHotspots'
): CanActivateFn {
  return () => {
    const router = inject(Router);

    return inject(StatusService)
      .loadStatus()
      .pipe(map((status) => status[analysis] || router.parseUrl('/graph')));
  };
}
