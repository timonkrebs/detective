import { FileTrend } from '../../../model/trend-analysis-result';

import { calculateFolderMetrics } from './metrics-utils';
import { filterFilesByScopes } from './tree-utils';
import { aggregateTrendData, getLatestState } from './trend-utils';

/**
 * Each version of a file: day, complexity, lines, added and removed lines. The
 * .NET backend also knows the number of the commit.
 */
type Version = [string, number, number, number, number, number?];

function trend(filePath: string, ...versions: Version[]): FileTrend {
  const commits = versions.map(
    ([day, complexity, totalLines, linesAdded, linesRemoved, number]) => ({
      ...{ commitHash: 'c' + (number ?? day), date: '2026-07-0' + day, number },
      ...{ author: '', message: '' },
      ...{ complexity, totalLines, linesAdded, linesRemoved },
    })
  );
  return {
    filePath,
    changeFrequency: commits.length,
    averageComplexity: 20,
    averageSize: 200,
    totalChanges: 7,
    commits,
    complexityTrend: commits.map(
      ({ commitHash: commit, date, number, complexity }) => ({
        ...{ commit, date, number, complexity },
      })
    ),
    sizeTrend: commits.map(({ commitHash: commit, date, totalLines }) => ({
      ...{ commit, date, lines: totalLines },
    })),
  };
}

/** The .NET backend begins with the state before the analyzed commits. */
function withStart(file: FileTrend, complexity: number, lines: number) {
  const point = { commit: 'start', date: '2026-06-30' };
  file.complexityTrend.unshift({ ...point, complexity });
  file.sizeTrend.unshift({ ...point, lines });
  return file;
}

function summarize(files: FileTrend[]) {
  const { complexityTrend, sizeTrend } = aggregateTrendData(files);
  return complexityTrend.map(({ commit, date, complexity }, i) => {
    expect(sizeTrend[i]).toMatchObject({ commit, date });
    return [commit, complexity, sizeTrend[i].lines];
  });
}

describe('aggregateTrendData', () => {
  it('includes the files a commit did not touch', () => {
    const files = [
      withStart(trend('a', ['1', 4, 50, 10, 0], ['3', 6, 60, 10, 0]), 2, 40),
      withStart(trend('b', ['2', 9, 90, 5, 15]), 10, 100),
      trend('unchanged'),
    ];

    expect(summarize(files)).toEqual([
      ['start', 32, 340],
      ['c1', 34, 350],
      ['c2', 33, 340],
      ['c3', 35, 350],
    ]);
  });

  it('begins with what was there before the first new file', () => {
    const files = [
      trend('unchanged'),
      { ...trend('new', ['2', 1, 21, 20, 0]), isNew: true },
      { ...trend('new too', ['3', 2, 11, 10, 0]), isNew: true },
    ];

    expect(summarize(files)).toEqual([
      ['start', 20, 200],
      ['c2', 21, 221],
      ['c3', 23, 232],
    ]);
    // Nothing was there before
    expect(summarize(files.slice(1))).toEqual([
      ['c2', 1, 21],
      ['c3', 3, 32],
    ]);
  });

  it('claims nothing about that time if the backend does not tell', () => {
    const files = [
      trend('new', ['1', 1, 21, 20, 0]),
      trend('renamed', ['2', 3, 30, 1, 1]),
    ];

    expect(summarize(files)).toEqual([
      ['c1', 4, 51],
      ['c2', 4, 51],
    ]);
  });

  it('relies on a backend that knows which files are new', () => {
    const noLineNumbers = trend('new', ['2', 4, 40, 0, 0]);
    const empty = withStart(trend('old', ['1', 5, 10, 9, 0]), 1, 1);
    noLineNumbers.isNew = true;
    empty.isNew = false;

    expect(summarize([noLineNumbers, empty])).toEqual([
      ['start', 1, 1],
      ['c1', 5, 10],
      ['c2', 9, 50],
    ]);
  });

  it('counts a new file from the commit on that added it', () => {
    const files = [
      withStart(trend('old', ['1', 5, 10, 1, 1]), 5, 10),
      trend('new', ['2', 1, 21, 20, 0], ['3', 2, 22, 1, 0]),
    ];

    expect(summarize(files)).toEqual([
      ['start', 5, 10],
      ['c1', 5, 10],
      ['c2', 6, 31],
      ['c3', 7, 32],
    ]);
  });

  it('does not take files for new that the TypeScript backend sees changing', () => {
    const unknown = trend('unknown');
    unknown.averageComplexity = unknown.averageSize = 0;
    const files = [
      trend('a', ['1', 4, 50, 10, 0]),
      trend('b', ['2', 8, 100, 90, 95]),
      trend('rewritten', ['3', 1, 30, 29, 80]),
      unknown,
    ];

    expect(summarize(files)).toEqual([
      ['c1', 13, 180],
      ['c2', 13, 180],
      ['c3', 13, 180],
    ]);
  });

  it('combines the files of a commit and sorts the commits by date', () => {
    const files = [
      trend('b', ['3', 5, 10, 9, 0]),
      trend('a', ['1', 3, 10, 9, 0], ['3', 7, 20, 10, 0]),
    ];

    expect(summarize(files)).toEqual([
      ['c1', 3, 10],
      ['c3', 12, 30],
    ]);
  });

  it('relies on a backend that knows the order of the commits', () => {
    const files = [
      trend(
        'a',
        ['2', 4, 40, 39, 0, 1],
        ['2', 5, 50, 10, 0, 2],
        ['1', 9, 90, 40, 0, 3]
      ),
      trend('b', ['2', 1, 10, 9, 0, 2]),
    ];

    expect(summarize(files)).toEqual([
      ['c1', 4, 40],
      ['c2', 6, 60],
      ['c3', 10, 100],
    ]);
  });

  it('has nothing to show without changes', () => {
    expect(summarize([trend('unchanged')])).toEqual([]);
    expect(summarize([])).toEqual([]);
  });
});

describe('getLatestState', () => {
  it('is the last version, or the average if there is none', () => {
    const changed = trend('a', ['1', 9, 88, 1, 1], ['2', 56, 708, 1, 1]);
    expect(getLatestState(changed)).toEqual({ complexity: 56, lines: 708 });
    expect(getLatestState(trend('b'))).toEqual({ complexity: 20, lines: 200 });
  });
});

describe('calculateFolderMetrics', () => {
  it('describes the files as they are today', () => {
    const files = [
      trend('x/a', ['1', 9, 88, 1, 1], ['2', 56, 700, 1, 1]),
      trend(
        'x/b',
        ['1', 32, 300, 1, 1],
        ['2', 1, 100, 1, 1],
        ['3', 1, 90, 1, 1]
      ),
      trend('x/c'),
    ];

    expect(calculateFolderMetrics(files, 'src/x')).toMatchObject({
      folderName: 'x',
      fileCount: 3,
      avgComplexity: 25.67,
      minComplexity: 1,
      maxComplexity: 56,
      avgSize: 330,
      totalChanges: 21,
      avgChangeFreq: 1.67,
    });
  });
});

describe('filterFilesByScopes', () => {
  const files = ['main.ts', 'api/a.ts', 'api/x/b.ts', 'apis/c.ts'].map((name) =>
    trend(name)
  );
  const paths = (scopes?: string[]) =>
    filterFilesByScopes(files, scopes).map(({ filePath }) => filePath);

  it('shows the files of the selected folders', () => {
    expect(paths(['api'])).toEqual(['api/a.ts', 'api/x/b.ts']);
    expect(paths(['apis', 'main.ts'])).toEqual(['main.ts', 'apis/c.ts']);
    expect(paths([])).toHaveLength(4);
  });

  it('knows the root folder', () => {
    expect(paths(['.', 'api'])).toHaveLength(4);
  });
});
