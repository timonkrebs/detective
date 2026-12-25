import { inject } from '@angular/core';
import { patchState, signalStore, withMethods, withState } from '@ngrx/signals';
import { rxMethod } from '@ngrx/signals/rxjs-interop';
import { catchError, Observable, of, pipe, switchMap, tap } from 'rxjs';

import { HiddenCouplingService } from '../../data/hidden-coupling.service';
import { HiddenCoupling } from '../../model/hidden-coupling';
import { Limits } from '../../model/limits';
import { injectShowError } from '../../utils/error-handler';

export type HiddenCouplingFilter = {
  minTogether: number;
  words: string;
};

export type LoadOptions = {
  minTogether: number;
  limits: Limits;
};

export const HiddenCouplingStore = signalStore(
  { providedIn: 'root' },
  withState({
    filter: {
      minTogether: 5,
      words: '',
    } as HiddenCouplingFilter,
    /** The minimum of the last request: the slider may have moved on. */
    requestedMin: 0,
    /** Undefined before the first result and after a failed load. */
    pairs: undefined as HiddenCoupling[] | undefined,
    loading: false,
  }),
  withMethods(
    (
      store,
      hiddenCouplingService = inject(HiddenCouplingService),
      showError = injectShowError()
    ) => ({
      _load(options: LoadOptions): Observable<HiddenCoupling[] | undefined> {
        patchState(store, { loading: true, requestedMin: options.minTogether });

        return hiddenCouplingService
          .load(options.minTogether, options.limits)
          .pipe(
            catchError((err) => {
              showError(err);
              return of(undefined);
            })
          );
      },
    })
  ),
  withMethods((store) => ({
    updateFilter(filter: Partial<HiddenCouplingFilter>) {
      patchState(store, (state) => ({
        filter: {
          ...state.filter,
          ...filter,
        },
      }));
    },
    rxLoad: rxMethod<LoadOptions>(
      pipe(
        switchMap((options) => store._load(options)),
        tap((pairs) => patchState(store, { pairs, loading: false }))
      )
    ),
  }))
);
