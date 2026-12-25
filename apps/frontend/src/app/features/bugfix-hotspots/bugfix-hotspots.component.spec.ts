import {
  HttpParams,
  HttpRequest,
  provideHttpClient,
} from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import {
  ComponentFixture,
  fakeAsync,
  flush,
  TestBed,
  tick,
} from '@angular/core/testing';
import { provideNoopAnimations } from '@angular/platform-browser/animations';

import { LimitsStore } from '../../data/limits.store';
import { BugfixHotspot } from '../../model/bugfix-hotspot';
import { EventService } from '../../utils/event.service';

import { BugfixHotspotsComponent } from './bugfix-hotspots.component';

const scanner = file('Core/Scanner.cs', 9, 4);
const order = file('Web/orders/order.ts', 20, 5);
const map = file('Core/Map.cs', 40, 3);
const once = file('main.ts', 1, 1);

describe('BugfixHotspotsComponent', () => {
  let fixture: ComponentFixture<BugfixHotspotsComponent>;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [BugfixHotspotsComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideNoopAnimations(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(BugfixHotspotsComponent);
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  function answer(...files: BugfixHotspot[]): HttpParams {
    const request = http.expectOne(isBugfixHotspots);
    request.flush(files);
    fixture.detectChanges();
    return request.request.params;
  }

  function texts(selector: string): string[] {
    const elements = fixture.nativeElement.querySelectorAll(selector);
    return [...elements].map((e) => e.textContent.replace(/\s+/g, ' ').trim());
  }

  function enter(selector: string, value: unknown) {
    const input = fixture.nativeElement.querySelector(selector);
    input.value = value;
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  }

  function click(selector: string) {
    fixture.nativeElement.querySelector(selector).click();
    fixture.detectChanges();
  }

  it('shows the files in the order of the backend, and their fixes', () => {
    answer(scanner, order, map);

    expect(texts('td:not(.mat-column-latest)')).toEqual([
      ...['44 %', '4 of 9', 'Scanner.cs Core'],
      ...['25 %', '5 of 20', 'order.ts Web/orders'],
      ...['8 %', '3 of 40', 'Map.cs Core'],
    ]);
    expect(texts('summary')).toEqual(Array(3).fill('May 20, 2026: Fix 1'));
    expect(texts('tr:last-child li')).toEqual([
      'May 19, 2026: Fix 2',
      'May 18, 2026: Fix 3',
    ]);
  });

  it('shows files from the chosen number of fixes on', () => {
    expect(answer(once, scanner, order, map).get('minFixes')).toBe('1');
    expect(texts('td.mat-column-percent')).toEqual(['44 %', '25 %', '8 %']);

    enter('.min-fixes input', 5);
    expect(texts('td.mat-column-percent')).toEqual(['25 %']);

    enter('.min-fixes input', 1);
    expect(texts('tbody tr')[0]).toBe(
      '100 % 1 of 1 main.ts May 20, 2026: Fix 1'
    );
    expect(texts('summary')).toHaveLength(3); // nothing to open for the first one
  });

  it('sorts by the column someone clicks on', () => {
    answer(scanner, order, map);

    click('th.mat-column-fixes');
    expect(texts('td.mat-column-percent')).toEqual(['25 %', '44 %', '8 %']);

    click('th.mat-column-fileName');
    expect(texts('td.mat-column-percent')).toEqual(['8 %', '44 %', '25 %']);
  });

  it('finds the files with all words of the filter', () => {
    answer(scanner, order, map);

    enter('.words input', ' core  .CS ');
    expect(texts('td.mat-column-percent')).toEqual(['44 %', '8 %']);

    enter('.words input', 'core .ts');
    expect(texts('tbody tr')).toEqual(['No file matches the filter.']);
  });

  it('starts on the first page when the filter or the order changes', async () => {
    const files = Array.from({ length: 60 }, (_, i) => `File${i}.cs`);
    answer(...files.map((fileName) => file(fileName, 5, 5)));
    await fixture.whenStable();
    fixture.detectChanges();

    for (const change of [
      () => enter('.words input', 'file'),
      () => enter('.min-fixes input', 5),
      () => click('th.mat-column-fixes'),
    ]) {
      click('.mat-mdc-paginator-navigation-next');
      expect(texts('td.mat-column-fileName')).toEqual(files.slice(25, 50));

      change();
      expect(texts('td.mat-column-fileName')).toEqual(files.slice(0, 25));
    }
  });

  it('loads the files again when something else changes', fakeAsync(() => {
    expect(answer(map).get('limitCommits')).toBe('1000');

    TestBed.inject(LimitsStore).updateLimits({
      limitType: 'MONTHS',
      limitCommits: 0,
      limitMonths: 12,
    });
    fixture.detectChanges();
    enter('app-limits input', 6);
    tick(299);
    http.expectNone(isBugfixHotspots);
    tick(1);
    expect(answer(map).get('limitMonths')).toBe('6');

    // Someone selected other modules in the tree.
    TestBed.inject(EventService).filterChanged.next();
    expect(texts('td.mat-column-percent')).toEqual(['8 %']);
    answer(order);
    expect(texts('td.mat-column-percent')).toEqual(['25 %']);

    // The slider and the filter need no request, see http.verify() above.
    enter('.min-fixes input', 1);
    enter('.words input', 'order');
    tick(300);
    flush();
  }));

  it('does not let the help text of a column block the slider above', fakeAsync(() => {
    answer(map);

    const header = fixture.nativeElement.querySelector('.mat-column-fixes');
    header.dispatchEvent(new Event('mouseenter'));
    tick();

    const help = document.querySelector('.mat-mdc-tooltip-panel');
    expect(help?.classList).toContain('mat-mdc-tooltip-panel-non-interactive');
    flush();
  }));

  it('ignores an outdated answer, and the tree once someone left the page', () => {
    TestBed.inject(EventService).filterChanged.next();
    const [outdated, latest] = http.match(isBugfixHotspots);
    expect(outdated.cancelled).toBe(true);
    latest.flush([]);

    fixture.destroy();
    TestBed.inject(EventService).filterChanged.next();
    http.expectNone(isBugfixHotspots);
  });

  it('tells why there is nothing to see, and recovers from a failure', () => {
    jest.spyOn(console, 'error').mockImplementation();
    expect(texts('tbody tr')).toEqual(['Analyzing the git history ...']);

    answer(once);
    expect(texts('tbody tr')).toEqual([
      'No file with 3 or more commits recognized as a bug fix.',
    ]);

    TestBed.inject(EventService).filterChanged.next();
    const failure = { status: 500, statusText: 'Error' };
    http.expectOne(isBugfixHotspots).flush({ message: 'No git' }, failure);
    fixture.detectChanges();
    expect(texts('tbody tr')).toEqual(['The analysis failed.']);
    expect(document.body.textContent).toContain('No git');

    TestBed.inject(EventService).filterChanged.next();
    answer(map);
    expect(texts('td.mat-column-percent')).toEqual(['8 %']);
  });
});

function isBugfixHotspots({ url }: HttpRequest<unknown>): boolean {
  return url === '/api/bugfix-hotspots';
}

function file(fileName: string, commits: number, fixes: number): BugfixHotspot {
  return {
    fileName,
    commits,
    fixes: Array.from({ length: fixes }, (_, i) => ({
      date: `2026-05-${20 - i}T12:00:00+02:00`,
      message: `Fix ${i + 1}`,
    })),
    percent: Math.round((100 * fixes) / commits),
  };
}
