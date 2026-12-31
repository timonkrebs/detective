import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideNoopAnimations } from '@angular/platform-browser/animations';

import { StatusStore } from '../../data/status.store';
import { Status } from '../../model/status';
import { FileTrend } from '../../model/trend-analysis-result';

import { TrendAnalysisComponent } from './trend-analysis.component';

jest.mock('echarts', () => ({
  init: () => ({ setOption: jest.fn(), resize: jest.fn(), dispose: jest.fn() }),
}));

/** Takes the place of the connection to the backend. */
class Connection {
  static latest: Connection;
  onmessage?: (event: { data: string }) => void;

  constructor(readonly url: string) {
    Connection.latest = this;
  }

  send(event: object) {
    this.onmessage?.({ data: JSON.stringify(event) });
  }

  close() {
    this.onmessage = undefined;
  }
}

const context = file('Core/Context.cs', [9, 10, 56]);
const memo = file('Core/Memo.cs', [32, 1]);
const signal = file('Core/Signal.cs', [7, 7]);
const unchanged = file('Core/Unchanged.cs', []);
const page = file('Web/page.ts', [2, 3]);

function file(filePath: string, complexities: number[]): FileTrend {
  const commits = complexities.map((complexity, i) => ({
    ...{ commitHash: `commit${i}`, date: `2026-07-0${i + 1}T00:00:00Z` },
    ...{ author: 'Ann', message: `Change ${i}`, complexity },
    ...{ linesAdded: 5, linesRemoved: 1, totalLines: complexity * 10 },
  }));
  return {
    ...{ filePath, commits, changeFrequency: commits.length, totalChanges: 0 },
    ...{ averageComplexity: 25, averageSize: 250 },
    complexityTrend: commits.map(
      ({ commitHash: commit, date, complexity }) => ({
        ...{ commit, date, complexity },
      })
    ),
    sizeTrend: commits.map(
      ({ commitHash: commit, date, totalLines: lines }) => ({
        ...{ commit, date, lines },
      })
    ),
  };
}

describe('TrendAnalysisComponent', () => {
  let fixture: ComponentFixture<TrendAnalysisComponent>;
  let http: HttpTestingController;

  beforeEach(() => {
    Object.assign(globalThis, {
      EventSource: Connection,
      ResizeObserver: class {
        observe = jest.fn();
        unobserve = jest.fn();
        disconnect = jest.fn();
      },
    });
    jest.spyOn(console, 'log').mockImplementation();
    TestBed.configureTestingModule({
      imports: [TrendAnalysisComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideNoopAnimations(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => jest.restoreAllMocks());

  function open(scopes: string[], status: Partial<Status> = {}) {
    TestBed.inject(StatusStore).load();
    http.expectOne('/api/status').flush({ commits: 100, ...status });
    fixture = TestBed.createComponent(TrendAnalysisComponent);
    http.expectOne('/api/config').flush({ scopes, groups: [], teams: {} });
    fixture.detectChanges();
  }

  function finish(...files: FileTrend[]) {
    const summary = { commitsAnalyzed: 100, filesAnalyzed: files.length };
    Connection.latest.send({
      ...{ type: 'final_result', message: 'Done', progress: 100 },
      data: { files, summary },
    });
    fixture.detectChanges();
  }

  function texts(selector: string, root = fixture.nativeElement): string[] {
    return [...root.querySelectorAll(selector)].map((e) =>
      e.textContent.replace(/\s+/g, ' ').trim()
    );
  }

  function click(selector: string, text: string, root = fixture.nativeElement) {
    const elements: HTMLElement[] = [...root.querySelectorAll(selector)];
    elements.find((e) => e.textContent?.includes(text))?.click();
    fixture.detectChanges();
  }

  function select(folder: string, fileName: string) {
    if (!texts('.file-node').some((node) => node.includes(fileName))) {
      click('app-folder-tree-node button', '', folderNode(folder));
    }
    click('.file-node', fileName);
  }

  function folderNode(folder: string) {
    const nodes = [
      ...fixture.nativeElement.querySelectorAll('app-folder-tree-node'),
    ];
    return nodes.find((e) => e.textContent.includes(folder)).parentElement;
  }

  it('asks for a hundred commits and says that this takes a while', () => {
    open(['Core']);

    expect(Connection.latest.url).toBe(
      '/api/trend-analysis/stream?maxCommits=100'
    );
    expect(texts('.file-tree')[0]).toContain('Analyzing the history ...');

    finish(context);
    expect(texts('.file-tree')[0]).toContain('Core');
  });

  it('counts the files of the selected modules', () => {
    open(['Core']);
    finish(context, memo, unchanged, page);
    expect(texts('.panel-header .file-count')).toEqual([
      '3 / 4 files (filtered)',
    ]);
  });

  it('shows all files if the project is in the root folder', () => {
    open(['.']);
    finish(context, memo, unchanged, page);
    expect(texts('.panel-header .file-count')).toEqual(['4 files']);
  });

  it('shows what the files are like today', () => {
    open(['Core']);
    finish(context, memo, unchanged);
    select('Core', 'Context.cs');

    expect(texts('.file-node .complexity')).toEqual(['C: 56', 'C: 1', 'C: 25']);
    expect(texts('.metric-card').slice(1, 3)).toEqual([
      'Complexity9 → 56',
      'Size90 → 560 lines',
    ]);
    expect(texts('app-recent-commits-table mat-row .commit-message')).toEqual([
      'Change 2',
      'Change 1',
      'Change 0',
    ]);
  });

  it('shows what is known so far, even if the latest commit comes first', () => {
    open(['Core']);
    const newestFirst = file('Core/Context.cs', [9, 10, 56]);
    newestFirst.commits.reverse();
    newestFirst.complexityTrend.reverse();
    newestFirst.sizeTrend.reverse();
    for (const [type, trend] of [
      ['initial_files', { ...unchanged, filePath: 'Core/Context.cs' }],
      ['commit_complete', newestFirst],
    ])
      Connection.latest.send({ type, progress: 50, data: { files: [trend] } });
    fixture.detectChanges();
    select('Core', 'Context.cs');

    expect(texts('.file-node .complexity')).toEqual(['C: 56']);
    expect(texts('.metric-card').slice(1, 3)).toEqual([
      'Complexity9 → 56',
      'Size90 → 560 lines',
    ]);
    expect(texts('app-recent-commits-table .commit-message')[0]).toBe(
      'Change 2'
    );
  });

  it('shows a value only once if it did not change', () => {
    open(['Core']);
    finish(signal);
    select('Core', 'Signal.cs');
    expect(texts('.metric-card').slice(1, 3)).toEqual([
      'Complexity7',
      'Size70 lines',
    ]);
  });

  it('shows what the files of a folder are like today', () => {
    open(['Core']);
    finish(context, memo, unchanged, page);
    click('.folder-node', 'Core');

    expect(texts('.folder-file-item .complexity')).toEqual([
      'C: 56',
      'C: 1',
      'C: 25',
    ]);
    expect(texts('.metric-card').slice(0, 3)).toEqual([
      'Files in Folder3',
      'Avg Complexity27.33',
      'Complexity Range1 - 56',
    ]);
    expect(texts('app-trend-chart')).toHaveLength(2);
  });

  it('does not show the charts of another file', () => {
    open(['Core']);
    finish(context, unchanged);
    select('Core', 'Context.cs');
    expect(texts('app-trend-chart h4')).toEqual([
      'Complexity Trend',
      'Size Trend',
    ]);

    select('Core', 'Unchanged.cs');
    expect(texts('app-trend-chart')).toEqual([]);
    expect(texts('.trend-details')[0]).toContain(
      'None of the analyzed commits changed this file.'
    );
    expect(texts('.metric-card')[1]).toBe('Complexity25');
  });

  it('shows no charts for a folder without changes', () => {
    open(['Core']);
    finish(unchanged);
    click('.folder-node', 'Core');

    expect(texts('app-trend-chart')).toEqual([]);
    expect(texts('.trend-details')[0]).toContain(
      'None of the analyzed commits changed a file in this folder.'
    );
    expect(texts('.folder-file-item .complexity')).toEqual(['C: 25']);
  });

  it('opens the X-Ray of a file', () => {
    open(['Core']);
    finish(context, memo);
    select('Core', 'Memo.cs');
    expect(texts('.file-actions')).toHaveLength(1);

    click('button', 'Complexity Spikes');
    click('.row.clickable', 'Core/Context.cs', document.body);
    expect(texts('app-x-ray-dialog', document.body)).toHaveLength(1);
    expect(texts('.trend-header h3')).toEqual(['Memo.cs']);
  });

  it('shows the trend instead if the backend has no X-Ray', async () => {
    open(['Core', 'Web'], { xRay: false });
    finish(context, memo, page);
    select('Core', 'Memo.cs');
    expect(texts('.file-actions')).toEqual([]);
    expect(texts('.file-node .file-name')).toEqual(['Context.cs', 'Memo.cs']);

    click('button', 'Complexity Spikes');
    click('.row.clickable', 'Web/page.ts', document.body);
    expect(texts('app-x-ray-dialog', document.body)).toEqual([]);
    expect(texts('.trend-header h3')).toEqual(['page.ts']);
    expect(texts('.file-node .file-name')).toContain('page.ts');
    await fixture.whenStable();
    expect(texts('app-hotspots-dialog', document.body)).toEqual([]);
  });
});
