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
import { HiddenCoupling } from '../../model/hidden-coupling';
import { EventService } from '../../utils/event.service';

import { HiddenCouplingComponent } from './hidden-coupling.component';

const map = pair('Core/Map.cs', 'Core/MapReduce.cs', 34, 45, 76);
const order = pair('Api/OrderDto.cs', 'Web/orders/order.ts', 9, 14, 64);
const main = pair('Web/orders/order.ts', 'main.ts', 10, 40, 25);

describe('HiddenCouplingComponent', () => {
  let fixture: ComponentFixture<HiddenCouplingComponent>;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [HiddenCouplingComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideNoopAnimations(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(HiddenCouplingComponent);
    fixture.detectChanges();
  });

  afterEach(() => http.verify());

  function answer(...pairs: HiddenCoupling[]): HttpParams {
    const request = http.expectOne(isHiddenCoupling);
    request.flush(pairs);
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

  it('shows the pairs in the order of the backend', () => {
    answer(map, order, main);

    expect(texts('tbody tr')).toEqual([
      '76 % 34 of 45 Map.cs Core MapReduce.cs Core',
      '64 % 9 of 14 OrderDto.cs Api order.ts Web/orders',
      '25 % 10 of 40 order.ts Web/orders main.ts',
    ]);
  });

  it('sorts by the column someone clicks on', () => {
    answer(map, order, main);

    click('th.mat-column-together');
    expect(texts('td.mat-column-percent')).toEqual(['76 %', '25 %', '64 %']);

    click('th.mat-column-fileA');
    expect(texts('td.mat-column-percent')).toEqual(['64 %', '76 %', '25 %']);
  });

  it.each([
    ['', [map, order, main]],
    ['order', [order, main]],
    ['.CS .ts', [order]],
    [' main  web/orders ', [main]],
    ['.cs main', []],
  ])('finds the pairs with all words of "%s"', (words, expected) => {
    answer(map, order, main);

    enter('.words input', words);

    expect(texts('td.mat-column-percent')).toEqual(
      expected.map(({ percent }) => `${percent} %`)
    );
  });

  it('starts on the first page when the filter or the order changes', async () => {
    const files = Array.from({ length: 60 }, (_, i) => `File${i}.cs`);
    answer(...files.map((file) => pair(file, 'Other.cs', 5, 5, 100)));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(texts('td.mat-column-fileA')).toEqual(files.slice(0, 25));

    click('.mat-mdc-paginator-navigation-next');
    expect(texts('td.mat-column-fileA')).toEqual(files.slice(25, 50));

    enter('.words input', 'other');
    expect(texts('td.mat-column-fileA')).toEqual(files.slice(0, 25));

    click('.mat-mdc-paginator-navigation-next');
    click('th.mat-column-together');
    expect(texts('td.mat-column-fileA')).toEqual(files.slice(0, 25));
  });

  it('loads the pairs again when something else changes', fakeAsync(() => {
    const params = answer(map);
    expect(params.get('minTogether')).toBe('5');
    expect(params.get('limitCommits')).toBe('1000');

    enter('.min-together input', 9);
    tick(200);
    enter('.min-together input', 10);
    tick(299);
    http.expectNone(isHiddenCoupling);
    tick(1);
    expect(answer(map).get('minTogether')).toBe('10');

    TestBed.inject(LimitsStore).updateLimits({
      limitType: 'MONTHS',
      limitCommits: 0,
      limitMonths: 12,
    });
    fixture.detectChanges();
    enter('app-limits input', 6);
    tick(300);
    expect(answer(map).get('limitMonths')).toBe('6');

    // Someone selected other modules in the tree.
    TestBed.inject(EventService).filterChanged.next();
    expect(texts('td.mat-column-percent')).toEqual(['76 %']);
    expect(answer(order).get('minTogether')).toBe('10');
    expect(texts('td.mat-column-percent')).toEqual(['64 %']);
    flush();
  }));

  it('does not let the help text of a column block the slider above', fakeAsync(() => {
    answer(map);

    const header = fixture.nativeElement.querySelector('.mat-column-together');
    header.dispatchEvent(new Event('mouseenter'));
    tick();

    const help = document.querySelector('.mat-mdc-tooltip-panel');
    expect(help?.classList).toContain('mat-mdc-tooltip-panel-non-interactive');
    flush();
  }));

  it('ignores an outdated answer, and the tree once someone left the page', () => {
    TestBed.inject(EventService).filterChanged.next();
    const [outdated, latest] = http.match(isHiddenCoupling);
    expect(outdated.cancelled).toBe(true);
    latest.flush([]);

    fixture.destroy();
    TestBed.inject(EventService).filterChanged.next();
    http.expectNone(isHiddenCoupling);
  });

  it('tells why there is nothing to see', () => {
    jest.spyOn(console, 'error').mockImplementation();
    const reload = () => TestBed.inject(EventService).filterChanged.next();
    expect(texts('tbody tr')).toEqual([
      'Analyzing the dependencies and the git history ...',
    ]);

    answer(map);
    enter('.words input', 'order');
    expect(texts('tbody tr')).toEqual(['No pair of files matches the filter.']);

    reload();
    const failure = { status: 500, statusText: 'Error' };
    http.expectOne(isHiddenCoupling).flush({ message: 'No git' }, failure);
    fixture.detectChanges();
    expect(texts('tbody tr')).toEqual(['The analysis failed.']);
    expect(document.body.textContent).toContain('No git');

    reload();
    enter('.min-together input', 9);
    answer();
    expect(texts('tbody tr')).toEqual([
      'No hidden coupling with at least 5 common commits.',
    ]);
  });
});

function isHiddenCoupling({ url }: HttpRequest<unknown>): boolean {
  return url === '/api/hidden-coupling';
}

function pair(
  fileA: string,
  fileB: string,
  together: number,
  commits: number,
  percent: number
): HiddenCoupling {
  return { fileA, fileB, together, commits, percent };
}
