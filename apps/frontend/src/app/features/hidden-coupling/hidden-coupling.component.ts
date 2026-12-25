import { Component, computed, effect, inject, viewChild } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatIconModule } from '@angular/material/icon';
import { MatInputModule } from '@angular/material/input';
import { MatPaginator } from '@angular/material/paginator';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSliderModule } from '@angular/material/slider';
import { MatSort, MatSortModule } from '@angular/material/sort';
import { MatTableDataSource, MatTableModule } from '@angular/material/table';
import { MatTooltipModule } from '@angular/material/tooltip';
import { combineLatest, startWith } from 'rxjs';

import { LimitsStore } from '../../data/limits.store';
import { StatusStore } from '../../data/status.store';
import { HiddenCoupling } from '../../model/hidden-coupling';
import { Limits } from '../../model/limits';
import { clickThroughTooltips } from '../../ui/click-through-tooltips';
import { FileNamePipe } from '../../ui/file-name.pipe';
import { FolderPathPipe } from '../../ui/folder-path.pipe';
import { LimitsComponent } from '../../ui/limits/limits.component';
import { containsAllWords } from '../../utils/contains-all-words';
import { debounceTimeSkipFirst } from '../../utils/debounce';
import { EventService } from '../../utils/event.service';

import {
  HiddenCouplingFilter,
  HiddenCouplingStore,
} from './hidden-coupling.store';

@Component({
  selector: 'app-hidden-coupling',
  standalone: true,
  imports: [
    FormsModule,
    MatFormFieldModule,
    MatIconModule,
    MatInputModule,
    MatPaginator,
    MatProgressBarModule,
    MatSliderModule,
    MatSortModule,
    MatTableModule,
    MatTooltipModule,
    FileNamePipe,
    FolderPathPipe,
    LimitsComponent,
  ],
  providers: [clickThroughTooltips],
  templateUrl: './hidden-coupling.component.html',
  styleUrls: ['../../ui/file-table.css', './hidden-coupling.component.css'],
})
export class HiddenCouplingComponent {
  private statusStore = inject(StatusStore);
  private limitsStore = inject(LimitsStore);
  private hiddenCouplingStore = inject(HiddenCouplingStore);

  private eventService = inject(EventService);

  totalCommits = this.statusStore.commits;
  limits = this.limitsStore.limits;

  minTogether = this.hiddenCouplingStore.filter.minTogether;
  words = this.hiddenCouplingStore.filter.words;

  loading = this.hiddenCouplingStore.loading;
  pairs = this.hiddenCouplingStore.pairs;

  sort = viewChild.required(MatSort);
  paginator = viewChild.required(MatPaginator);

  columns = ['percent', 'together', 'fileA', 'fileB'];
  dataSource = new MatTableDataSource<HiddenCoupling>();

  reasonForNoRows = computed(() => {
    if (this.loading()) {
      return 'Analyzing the dependencies and the git history ...';
    }
    if (!this.pairs()) {
      return 'The analysis failed.';
    }
    if (this.pairs()?.length) {
      return 'No pair of files matches the filter.';
    }
    const minTogether = this.hiddenCouplingStore.requestedMin();
    return `No hidden coupling with at least ${minTogether} common commits.`;
  });

  constructor() {
    // ".cs .ts" finds the pairs of a C# and a TypeScript file.
    this.dataSource.filterPredicate = (pair, words) =>
      containsAllWords(`${pair.fileA} ${pair.fileB}`, words);

    effect(() => {
      this.dataSource.sort = this.sort();
      this.dataSource.paginator = this.paginator();
    });

    effect(() => {
      this.dataSource.data = this.pairs() ?? [];
      this.dataSource.filter = this.words();
      this.paginator().firstPage();
    });

    const loadOptions$ = combineLatest({
      minTogether: toObservable(this.minTogether).pipe(
        debounceTimeSkipFirst(300)
      ),
      limits: toObservable(this.limits).pipe(debounceTimeSkipFirst(300)),
      filterChanged: this.eventService.filterChanged.pipe(startWith(null)),
    }).pipe(takeUntilDestroyed());

    this.hiddenCouplingStore.rxLoad(loadOptions$);
  }

  updateFilter(filter: Partial<HiddenCouplingFilter>): void {
    this.hiddenCouplingStore.updateFilter(filter);
  }

  updateLimits(limits: Limits): void {
    this.limitsStore.updateLimits(limits);
  }
}
