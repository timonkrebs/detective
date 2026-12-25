import { computed, inject } from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withMethods,
  withState,
} from '@ngrx/signals';
import { rxMethod } from '@ngrx/signals/rxjs-interop';
import { catchError, Observable, of, pipe, switchMap, tap } from 'rxjs';

import { BugfixHotspotService } from '../../data/bugfix-hotspot.service';
import { BugfixHotspot } from '../../model/bugfix-hotspot';
import { Limits } from '../../model/limits';
import { injectShowError } from '../../utils/error-handler';

export type BugfixHotspotsFilter = {
  minFixes: number;
  words: string;
};

export const BugfixHotspotsStore = signalStore(
  { providedIn: 'root' },
  withState({
    filter: {
      minFixes: 3,
      words: '',
    } as BugfixHotspotsFilter,
    /** Undefined before the first result and after a failed load. */
    files: undefined as BugfixHotspot[] | undefined,
    loading: false,
  }),
  withComputed((store) => ({
    hotspots: computed(() =>
      store
        .files()
        ?.filter(({ fixes }) => fixes.length >= store.filter.minFixes())
    ),
  })),
  withMethods(
    (
      store,
      bugfixHotspotService = inject(BugfixHotspotService),
      showError = injectShowError()
    ) => ({
      _load(limits: Limits): Observable<BugfixHotspot[] | undefined> {
        patchState(store, { loading: true });

        // All files with a fix, so that the slider works without a request.
        return bugfixHotspotService.load(1, limits).pipe(
          catchError((err) => {
            showError(err);
            return of(undefined);
          })
        );
      },
    })
  ),
  withMethods((store) => ({
    updateFilter(filter: Partial<BugfixHotspotsFilter>) {
      patchState(store, (state) => ({
        filter: {
          ...state.filter,
          ...filter,
        },
      }));
    },
    rxLoad: rxMethod<Limits>(
      pipe(
        switchMap((limits) => store._load(limits)),
        tap((files) => patchState(store, { files, loading: false }))
      )
    ),
  }))
);
