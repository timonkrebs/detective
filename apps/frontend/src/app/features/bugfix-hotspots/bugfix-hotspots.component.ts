import { DatePipe } from '@angular/common';
import {
  Component,
  computed,
  effect,
  inject,
  untracked,
  viewChild,
} from '@angular/core';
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
import { combineLatest, map, startWith } from 'rxjs';

import { LimitsStore } from '../../data/limits.store';
import { StatusStore } from '../../data/status.store';
import { BugfixHotspot } from '../../model/bugfix-hotspot';
import { Limits } from '../../model/limits';
import { clickThroughTooltips } from '../../ui/click-through-tooltips';
import { FileNamePipe } from '../../ui/file-name.pipe';
import { FolderPathPipe } from '../../ui/folder-path.pipe';
import { LimitsComponent } from '../../ui/limits/limits.component';
import { containsAllWords } from '../../utils/contains-all-words';
import { debounceTimeSkipFirst } from '../../utils/debounce';
import { EventService } from '../../utils/event.service';

import {
  BugfixHotspotsFilter,
  BugfixHotspotsStore,
} from './bugfix-hotspots.store';

@Component({
  selector: 'app-bugfix-hotspots',
  standalone: true,
  imports: [
    DatePipe,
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
  templateUrl: './bugfix-hotspots.component.html',
  styleUrls: ['../../ui/file-table.css', './bugfix-hotspots.component.css'],
})
export class BugfixHotspotsComponent {
  private statusStore = inject(StatusStore);
  private limitsStore = inject(LimitsStore);
  private bugfixHotspotsStore = inject(BugfixHotspotsStore);

  private eventService = inject(EventService);

  totalCommits = this.statusStore.commits;
  limits = this.limitsStore.limits;

  minFixes = this.bugfixHotspotsStore.filter.minFixes;
  words = this.bugfixHotspotsStore.filter.words;

  loading = this.bugfixHotspotsStore.loading;
  hotspots = this.bugfixHotspotsStore.hotspots;

  sort = viewChild.required(MatSort);
  paginator = viewChild.required(MatPaginator);

  columns = ['percent', 'fixes', 'fileName', 'latest'];
  dataSource = new MatTableDataSource<BugfixHotspot>();

  reasonForNoRows = computed(() => {
    if (this.loading()) {
      return 'Analyzing the git history ...';
    }
    if (!this.hotspots()) {
      return 'The analysis failed.';
    }
    if (this.hotspots()?.length) {
      return 'No file matches the filter.';
    }
    return `No file with ${this.minFixes()} or more commits recognized as a bug fix.`;
  });

  constructor() {
    this.dataSource.filterPredicate = ({ fileName }, words) =>
      containsAllWords(fileName, words);
    this.dataSource.sortingDataAccessor = (hotspot, column) =>
      column === 'fixes'
        ? hotspot.fixes.length
        : hotspot[column as 'percent' | 'fileName'];

    effect(() => {
      this.dataSource.sort = this.sort();
      this.dataSource.paginator = this.paginator();
    });

    effect(() => {
      const hotspots = this.hotspots() ?? [];
      const words = this.words();
      const paginator = this.paginator();
      // This draws the rows at once. As they contain an @if, that marks the
      // view queries as changed, which an effect must not do.
      untracked(() => {
        this.dataSource.data = hotspots;
        this.dataSource.filter = words;
        paginator.firstPage();
      });
    });

    const limits$ = combineLatest({
      limits: toObservable(this.limits).pipe(debounceTimeSkipFirst(300)),
      filterChanged: this.eventService.filterChanged.pipe(startWith(null)),
    }).pipe(
      map(({ limits }) => limits),
      takeUntilDestroyed()
    );

    this.bugfixHotspotsStore.rxLoad(limits$);
  }

  updateFilter(filter: Partial<BugfixHotspotsFilter>): void {
    this.bugfixHotspotsStore.updateFilter(filter);
  }

  updateLimits(limits: Limits): void {
    this.limitsStore.updateLimits(limits);
  }
}
